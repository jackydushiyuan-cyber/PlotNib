"""AutoCAD Core Console on fresh copies only, no CAD commands from projects."""
from __future__ import annotations
from hashlib import sha256
from pathlib import Path
import importlib.util
import tempfile
import os
import json
import shutil

SCRIPT = "\r\n".join((
    '(princ (list "VIEW" (getvar "TILEMODE") (getvar "VIEWCTR") (getvar "VIEWSIZE")))',
    '(command "_.AUDIT" "_No")',
    '(command "_.DXFOUT" (strcat (getvar "DWGPREFIX") "read.dxf") "16")',
    '_.QUIT', '_Yes', ''))


def scan(state, folder, acad_root, parent):
    if os.name!="nt":
        raise ValueError("本机扫描需要 Windows 版 AutoCAD。其他平台可读取已有的核查目录")
    exe=Path(acad_root)/"accoreconsole.exe"
    if not exe.is_absolute() or exe.is_symlink() or not exe.is_file():
        raise ValueError("请指定本机可信 AutoCAD 安装目录的绝对路径")
    path=Path(__file__).resolve().parents[1]/"core_console.py"
    spec=importlib.util.spec_from_file_location("core_console",path)
    cc=importlib.util.module_from_spec(spec)
    spec.loader.exec_module(cc)
    files=sorted(state["reports"]["cad"],key=lambda x:x["name"])
    root=Path(tempfile.mkdtemp(prefix="cad-evidence-",dir=parent)).resolve()
    for i,f in enumerate(files,1):
        src=Path(folder)/f["name"]
        if src.is_symlink() or not src.is_file() or src.stat().st_size!=f["size"]:
            raise ValueError(f"第 {i} 张与登记副本不同，请先重新登记")
        w=root/str(i)
        w.mkdir()
        dst=w/"input.dwg"
        shutil.copyfile(src,dst)
        if sha256(dst.read_bytes()).hexdigest()!=f["sha256"]:
            raise ValueError("DWG 已变更，请退回工作副本并重新登记")
        script=w/"scan.scr"
        script.write_bytes(SCRIPT.encode("ascii"))
        log=w/"log"
        job=cc.run_console([exe,"/i",dst,"/s",script],log,120)
        if job.returncode or not (w/"read.dxf").is_file():
            raise ValueError(f"AutoCAD 未完成第 {i} 张读回。请检查 {log}")
        if sha256(dst.read_bytes()).hexdigest()!=f["sha256"] or sha256(src.read_bytes()).hexdigest()!=f["sha256"]:
            raise ValueError("扫描时 DWG 发生变化，请重新登记并核查")
    # Persist a file inventory only after all five hosts finish.
    items={f"{i}/{n}":sha256((root/str(i)/n).read_bytes()).hexdigest() for i in range(1,6)
           for n in ("input.dwg","read.dxf","log")}
    (root/"evidence.json").write_text(json.dumps(dict(selection=state["picked"]["id"],files=items)),encoding="utf-8")
    return root
