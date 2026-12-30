"""Edit one independent, local DWG via AutoCAD 2024 Core Console.

Paths and library are trusted host configuration. Only ops comes from the
validated selection. The assistant cannot supply script fragments or paths.
"""
from hashlib import sha256
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
MAX_BYTES = 128 * 1024 * 1024


def _check(ok, msg):
    if not ok:
        raise ValueError(msg)


def _host():
    _check(os.name == "nt", "DWG 试改需要 Windows 和 AutoCAD 2024。")
    import winreg
    override = os.environ.get("PLOTNIB_ACAD")
    candidates = [Path(override)] if override else []
    if not override:
        try:
            with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Autodesk\AutoCAD\R24.3",
                                0, winreg.KEY_READ | winreg.KEY_WOW64_64KEY) as key:
                for i in range(winreg.QueryInfoKey(key)[0]):
                    name = winreg.EnumKey(key, i)
                    if name.startswith("ACAD-"):
                        with winreg.OpenKey(key, name) as sub:
                            try:
                                candidates.append(Path(winreg.QueryValueEx(sub, "AcadLocation")[0]))
                            except OSError:
                                pass
        except OSError:
            pass
        candidates.append(Path(os.environ["ProgramFiles"]) / "Autodesk/AutoCAD 2024")
    for root in candidates:
        if root.is_absolute() and (root / "accoreconsole.exe").is_file():
            return root
    raise RuntimeError("找不到 AutoCAD 2024。请将 PLOTNIB_ACAD 设为安装目录。")


def _compile(root, job):
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    _check(csc.is_file(), "需要 Windows .NET Framework 4.x x64 编译器。")
    cmd = [csc, "/nologo", "/codepage:65001", "/utf8output", "/optimize+", "/platform:x64",
           "/target:library", "/out:" + str(job / "PlotNibLive.dll"),
           "/r:System.Runtime.Serialization.dll",
           *["/r:" + str(root / (ref + ".dll")) for ref in ("acdbmgd", "accoremgd", "acmgd")],
           HERE / "cad_live.cs"]
    result = subprocess.run(cmd, cwd=job, capture_output=True, timeout=50,
                            creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise RuntimeError("CAD 编辑模块编译失败，请核对 AutoCAD 2024 与 .NET Framework 4.x。")


def _run(root, job):
    spec = importlib.util.spec_from_file_location("_dwg_live_core", HERE.parent / "core_console.py")
    util = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(util)
    script = job / "run.scr"
    # No data from comments, assistant, drawing names or paths enters command text.
    script.write_bytes(b'(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "PlotNibLive.dll"))\r\n'
                       b'PLOTNIBLIVEEDIT\r\n_.QUIT\r\n_Yes\r\n')
    result = util.run_console([root / "accoreconsole.exe", "/i", job / "host.dwg", "/s", script],
                              job / "run.log", timeout=150)
    if (job / "error.txt").exists():
        raise RuntimeError((job / "error.txt").read_text("utf-8-sig")[:500])
    if result.returncode or not (job / "result.json").exists():
        raise RuntimeError("AutoCAD 未能加载或完成独立编辑模块，请检查授权与本机加载策略。")
    return json.loads((job / "result.json").read_bytes())


def _path(path):
    p = Path(path).absolute()
    _check(p.suffix.lower() == ".dwg" and ".plotnib" not in map(str.lower, p.parts)
           and not str(p).startswith("\\\\") and ":" not in str(p)[2:]
           and all(x not in (".", "..") and not x.endswith((" ", ".")) for x in p.parts)
           and not re.match(r"^(?:CON|AUX|PRN|NUL|COM[0-9]|LPT[0-9])(?:[ .]|$)", p.name, re.I),
           "仅支持本机历史目录之外的 DWG。")
    for part in p.parents:
        info = part.lstat()
        _check(stat.S_ISDIR(info.st_mode) and not getattr(info, "st_file_attributes", 0) & 1024,
               "试改目录不能通过符号链接或重解析点。")
    return p


def _read(path):
    info = path.lstat()
    _check(stat.S_ISREG(info.st_mode) and not getattr(info, "st_file_attributes", 0) & 1024 and
           info.st_nlink == 1 and 6 < info.st_size <= MAX_BYTES, "DWG 需要是 128 MiB 内的独立普通文件。")
    data = path.read_bytes()
    _check(data[:6] in (b"AC1027", b"AC1032"), "独立试改仅支持 AC1027 和 AC1032。")
    return data


def _prepare(ops, library):
    _check(isinstance(ops, list) and 1 <= len(ops) <= 500, "一次需选 1 至 500 项。")
    rows, files, handles = [], {}, set()
    for item in ops:
        _check(isinstance(item, dict), "改图项格式有误。")
        op, handle = item.get("op"), item.get("handle")
        _check(isinstance(handle, str) and re.fullmatch("[1-9A-Fa-f][0-9A-Fa-f]{0,14}", handle)
               and handle.upper() not in handles, "图元编号无效或重复。")
        handles.add(handle.upper())
        row = dict(op=op, handle=handle.upper())
        if op in ("move", "copy"):
            key = "by"
            by = item.get(key)
            _check(isinstance(by, list) and len(by) == 2 and any(by) and
                   all(type(n) is int and abs(n) <= 1000000 for n in by), "位移应为非零向量，单位为整数毫米。")
            row[key] = by
        elif op == "setText":
            key = "text"
            value = item.get(key)
            _check(isinstance(value, str) and value.strip() and len(value.encode("utf-16-le")) <= 480
                   and value.isprintable() and "%<" not in value and ">%" not in value,
                   "请使用 240 字以内的普通单行文字。")
            row[key] = value
        elif op == "replaceBlock":
            key = "symbol"
            symbol = item.get(key)
            _check(isinstance(symbol, str) and symbol in library, "请选择已登记的本机图库符号。")
            entry = library[symbol]
            name = entry.get("block")
            _check(isinstance(name, str) and name.strip() and name.isprintable() and
                   len(name) < 256 and not any(c in name for c in r'\/:*?"<>|'),
                   "请选择普通静态图块。")
            path = Path(entry["file"])
            _check(path.is_absolute(), "请配置图库的绝对路径。")
            path = _path(path)
            pin = entry.get("sha256")
            _check(pin is None or isinstance(pin, str) and re.fullmatch("[0-9a-f]{64}", pin),
                   "图库校验码无效。")
            if path not in files:
                _check(len(files) < 32, "一次最多使用 32 个不同图库文件。")
                files[path] = [len(files), pin]
            elif pin:
                _check(not files[path][1] or files[path][1] == pin, "同一图库的摘要不一致。")
                files[path][1] = pin
            row.update(lib=files[path][0], block=name)
        else:
            raise ValueError("不支持该试改操作。")
        _check(set(item) == {"op", "handle", key}, "试改项含未授权字段。")
        rows.append(row)
    return rows, files


def apply(source: Path, output: Path, ops: list, library: dict) -> dict:
    """Generate a fresh file only after reopening the DWG and checking changes."""
    source, output = _path(source), _path(output)
    _check(not os.path.lexists(output), "试改仅写入新 DWG，不能覆盖已有文件。")
    rows, files = _prepare(ops, library)
    root = _host()
    data = _read(source)
    digest = sha256(data).hexdigest()
    with tempfile.TemporaryDirectory(prefix="dwglive-") as scratch:
        job = Path(scratch)
        (job / "input.dwg").write_bytes(data)
        shutil.copyfile(job / "input.dwg", job / "host.dwg")
        for path, (i, pin) in files.items():
            body = _read(path)
            _check(not pin or sha256(body).hexdigest() == pin, "图库内容已变化，请重新选型。")
            (job / ("library%d.dwg" % i)).write_bytes(body)
        (job / "plan.json").write_text(json.dumps(rows, ensure_ascii=True), encoding="ascii")
        _compile(root, job)
        result = _run(root, job)
        out = _read(job / "output.dwg")
        _check(out[:6] == data[:6] and out != data and result.get("ok") is True and
               result.get("reopened") is True and
               [c["handle"] for c in result["changes"]] == [r["handle"] for r in rows],
               "DWG 重开核对失败。")
        for row, change, item in zip(rows, result["changes"], ops):
            _check(row["op"] == change["op"], "重开后的操作类型有误。")
            if row["op"] == "replaceBlock":
                name = row["block"]
                _check(change["after"].startswith(name + " · "), "重开后图块名称有误。")
                change["block"] = name
                label = library[item["symbol"]].get("label") or name
                change["after"] = label + change["after"][len(name):]
        _check(_read(source) == data, "试改期间底图已改变，请重新选取。")
    # Only publish after successful verification and console cleanup.
    with output.open("xb") as stream:
        stream.write(out)
    return dict(result, base=digest, sha256=sha256(out).hexdigest(), format=data[:6].decode("ascii"))
