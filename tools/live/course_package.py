"""Verify the bytes going to the teacher. Works without a drawing host or the network."""
from __future__ import annotations
from hashlib import sha256
from io import BytesIO
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED, BadZipFile
import os
import re
import tempfile
import unicodedata
import zlib


MAX_FILE = 80 * 1024 * 1024
MAX_TOTAL = 240 * 1024 * 1024


def need(ok, message):
    if not ok:
        raise ValueError(message)


def names(course):
    return [f"建施-{n:02}_{name}.dwg" for n, name in enumerate(course.SHEETS, 1)]


def check_names(course, files):
    expected = names(course)
    need(sorted(f["name"] for f in files) == expected, "请登记建施-01 至 05 五张独立图纸，文件名按图号_图名.dwg")
    need(len({f["sha256"] for f in files}) == 5, "五张图出现内容相同的副本")
    need(all(6 < f["size"] <= MAX_FILE for f in files), "请核对 DWG 大小，单张上限 80 MB")


def parse_member(name):
    # The archive is never extracted. Reject ambiguous, hidden or device names on all platforms.
    parts = name.split("/")
    need(len(parts) in (1, 2) and all(
        p.isprintable() and not re.search(r'[\\:*?"<>|]', p)
        and p.strip() == p and not p.startswith(".") and not p.endswith(".")
        and not re.match(r"(?i)^(?:con|nul|prn|aux|com\d|lpt\d)(?:\.|$)", p)
        for p in parts), "归档文件名无效，只允许一个普通文件夹")
    return parts[:-1], parts[-1]


def unpack(data):
    root = None
    result = {}
    try:
        with ZipFile(BytesIO(data)) as z:
            info = z.infolist()
            need(len(info) in (6,7), "压缩包只收五张 DWG 和一份合订 PDF")
            need(sum(i.file_size for i in info)<=MAX_TOTAL, "压缩包展开后超过 240 MB")
            for i in info:
                need(i.orig_filename==i.filename and i.flag_bits&1==0, "文件不能加密或含特殊路径")
                if i.is_dir():
                    parent,leaf = parse_member(i.filename[:-1])
                    need(not parent and not i.file_size, "请去除多余目录")
                    parent=[leaf]
                else:
                    parent,leaf=parse_member(i.filename)
                if root is None:
                    root=parent
                need(root==parent, "请把六个文件放到同一目录")
                if i.is_dir():
                    continue
                need((i.external_attr >> 16) & 0o170000 in (0,0o100000), "请去除快捷方式或链接")
                need(leaf not in result and 0 < i.file_size <= MAX_FILE, "归档文件名重复或大小异常")
                result[leaf]=z.read(i)  # verifies CRC
            need(len(result)==6, "不可混入备份、锁文件、原生底稿或检查报告")
    except (BadZipFile, zlib.error, RuntimeError, NotImplementedError, EOFError) as exc:
        raise ValueError("ZIP 数据或校验码异常") from exc
    return result


def normalize(t):
    return re.sub(r"\s+", "", unicodedata.normalize("NFKC", t)).replace("∶", ":").replace("–","-")


def check_pdf(course, data, signatures):
    need(data.startswith(b"%PDF-") and b"%%EOF" in data[-2048:], "合订 PDF 不完整")
    try:
        from pypdf import PdfReader
    except ImportError:
        return ["当前运行环境缺少 pypdf，页数、图幅、顺序和图签待核"]
    pending=[]
    try:
        reader=PdfReader(BytesIO(data))
        need(not reader.is_encrypted and len(reader.pages)==5, "需要一份可读取的五页 PDF")
        for i,(page,name,scale) in enumerate(zip(reader.pages,course.SHEETS,course.SCALES),1):
            factor=25.4*float(page.get("/UserUnit",1))/72
            for box in [page.mediabox, page.cropbox]:
                w,h=float(box.width)*factor,float(box.height)*factor
                if page.rotation%180:
                    w,h=h,w
                need(abs(w-594)<2 and abs(h-420)<2, f"PDF 第 {i} 页图幅或裁剪框不符合横向 A2")
            need(page.get_contents() is not None, f"PDF 第 {i} 页缺少图面")
            text = normalize(page.extract_text() or "")
            ids=set(re.findall(r"建施-?(\d\d)(?!\d)", text))
            need(not ids or ids=={f"{i:02}"}, f"PDF 第 {i} 页图号与顺序不匹配")
            if not ids or name not in text or f"1:{scale}" not in text:
                pending.append(f"第 {i} 页图号、图名或比例无法完整读取，请检查 SHX 和打印结果")
            if len(signatures)!=5 or not signatures[i-1]:
                pending.append(f"第 {i} 页缺少 DWG 图签实测记录")
            else:
                # Compare locally without retaining the student's name, ID or teacher in the report.
                stamp=signatures[i-1]
                n=stamp["length"]
                if sha256(text[-n:].encode()).hexdigest()!=stamp["sha256"]:
                    # Drivers sometimes emit the title before the drawing text.
                    ok=any(sha256(text[pos:pos+n].encode()).hexdigest()==stamp["sha256"]
                           for pos in range(min(60000,max(0,len(text)-n+1))))
                    need(ok or not ids or name not in text,
                         f"PDF 第 {i} 页与 DWG 图签不一致，请检查学生信息、图号、图幅与比例")
                    if not ok:
                        pending.append(f"第 {i} 页图签需目视复核")
    except ValueError:
        raise
    except Exception as exc:
        raise ValueError("合订 PDF 无法解析，请在 AutoCAD 重新导出后核对") from exc
    return pending


def verify(course, cad, content, signatures=()):
    check_names(course, cad)
    need(len(content)==6 and sum(len(data) for data in content.values())<=MAX_TOTAL, "需要五张 DWG 和一份 PDF，合计不超过 240 MB")
    for f in cad:
        blob=content.get(f["name"])
        need(blob is not None and blob[:6]==b"AC1027" and len(blob)==f["size"]
             and sha256(blob).hexdigest()==f["sha256"], f'{f["name"]} 与已登记的 AC1027 不一致，请重新登记并校核')
    pdf=[k for k in content if k.lower().endswith(".pdf")]
    need(len(pdf)==1 and len(content[pdf[0]])<=MAX_FILE, "请附一份不超过 80 MB 的五页 PDF")
    pending=check_pdf(course,content[pdf[0]],signatures)
    return dict(count=6, pdf="已读五页、横向 A2、图号、比例和同版图签。" if not pending else "PDF 待复核。",
                pending=pending, members=[dict(name=k,size=len(v),sha256=sha256(v).hexdigest())
                                          for k,v in sorted(content.items())])


def delivery(course, state, paths, records):
    signatures=state.get("courseChecks",{}).get("titles",[])
    if len(paths)==1 and Path(paths[0]).suffix.lower()==".zip":
        need(records[0]["size"]<=MAX_TOTAL+1024*1024,"ZIP 体积超过上限")
        data=Path(paths[0]).read_bytes()
        need(sha256(data).hexdigest()==records[0]["sha256"],"ZIP 已更改")
        content=unpack(data)
    else:
        need(len(paths)==6 and all(f["size"]<=MAX_FILE for f in records)
             and sum(f["size"] for f in records)<=MAX_TOTAL, "请单独登记一个 ZIP，或同时登记五张 DWG 和合订 PDF")
        content={Path(p).name:Path(p).read_bytes() for p in paths}
        need(all(sha256(content[f["name"]]).hexdigest()==f["sha256"] for f in records), "归档文件正在变化")
    return verify(course,state["reports"]["cad"],content,signatures)


def prepare(course, state, paths, output):
    output=Path(output)
    need(output.suffix.lower()==".zip" and not output.exists() and not output.is_symlink(),
         "请选择未使用的 ZIP 文件名，避免覆盖历史包")
    need(output.parent.is_dir(), "请选择已存在的目标文件夹")
    files=[Path(p) for p in paths]
    need(len(files)==6 and all(p.is_file() and not p.is_symlink() and p.stat().st_size<=MAX_FILE for p in files)
         and sum(p.stat().st_size for p in files)<=MAX_TOTAL, "打包需要明确指定六份本地文件")
    content={p.name:p.read_bytes() for p in files}
    for name in content:
        parse_member(name)
    verify(course,state["reports"]["cad"],content,state.get("courseChecks",{}).get("titles",[]))
    with tempfile.TemporaryDirectory(dir=output.parent,prefix=".pn-pack-") as folder:
        work=Path(folder)/"checked.zip"
        with ZipFile(work,"x",compression=ZIP_DEFLATED) as z:
            for name in sorted(content):
                z.writestr(name,content[name])
        need(unpack(work.read_bytes())==content,"压缩包与输入文件的内容不符")
        # A same-volume non-replacing publish, after all checks. No touch of drawing timestamps.
        if os.name=="nt":
            os.rename(work,output)
        else:
            os.link(work,output)
    return output
