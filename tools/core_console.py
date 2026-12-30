"""AutoCAD 2024 Core Console runner for trusted, local drawing jobs."""
from dataclasses import dataclass
import os
from pathlib import Path
import stat
import subprocess
import time

_TAIL = b"m_kernelList still has 1 entry.\r\n"
_WARNING = "Can't delete temp file"
_MARKER = "PLOTNIB_STDOUT_CLEANUP"


@dataclass(frozen=True)
class ConsoleResult:
    returncode: int
    text: str
    pid: int
    cleanup: str


def _check_directory(folder, original):
    current = folder.lstat()
    if (not stat.S_ISDIR(current.st_mode) or not current.st_ino or
            current.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT or
            not os.path.samestat(original, current)):
        raise ValueError("scratch directory changed")


def _remove_tail(path, folder_id):
    """Check and dispose of the same file under an exclusive Windows handle."""
    import ctypes as c
    from ctypes import wintypes as w
    import msvcrt

    _check_directory(path.parent, folder_id)
    try:
        info = path.lstat()
    except FileNotFoundError:
        _check_directory(path.parent, folder_id)
        return "absent"
    if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or not info.st_ino or
            info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT or info.st_size != len(_TAIL)):
        raise ValueError("unexpected redirect file type, link count or length")
    kernel = c.WinDLL("kernel32", use_last_error=True)
    create = kernel.CreateFileW
    create.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, w.LPVOID, w.DWORD, w.DWORD, w.HANDLE]
    create.restype = w.HANDLE
    dispose = kernel.SetFileInformationByHandle
    dispose.argtypes = [w.HANDLE, c.c_int, w.LPVOID, w.DWORD]
    dispose.restype = w.BOOL
    # GENERIC_READ | DELETE, exclusive, OPEN_EXISTING, OPEN_REPARSE_POINT.
    handle = create(str(path), 0x80010000, 0, None, 3, 0x00200000, None)
    if handle == w.HANDLE(-1).value:
        raise c.WinError(c.get_last_error())
    try:
        fd = msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
    except BaseException:
        kernel.CloseHandle(w.HANDLE(handle))
        raise
    with os.fdopen(fd, "rb") as stream:
        actual = os.fstat(fd)
        _check_directory(path.parent, folder_id)
        if (not os.path.samestat(info, actual) or actual.st_nlink != 1 or
                stream.read(len(_TAIL) + 1) != _TAIL):
            raise ValueError("redirect identity or diagnostics changed")
        flag = c.c_ubyte(1)  # FileDispositionInfo, delete on handle close
        if not dispose(handle, 4, c.byref(flag), c.sizeof(flag)):
            raise c.WinError(c.get_last_error())
    _check_directory(path.parent, folder_id)
    try:
        path.lstat()
    except FileNotFoundError:
        return "removed"
    raise ValueError("redirect still exists after close")


def _finish(stream, log, folder, folder_id, pid, code):
    stream.seek(0)
    raw = stream.read()
    codec = "utf-16-le" if b"\0" in raw[:128] else "mbcs"
    text = raw.decode(codec, errors="replace")
    if _WARNING.casefold() not in text.casefold():
        return ConsoleResult(code, text, pid, "clean")
    # Derive from the private directory and actual child PID. Never delete a
    # filename parsed out of console text, even if the script prints a warning.
    path = folder / f"accc{pid}2"
    start = f"Redirect stdout (file: {path})."
    end = f"ERROR: {_WARNING} {path}. (errno=13)."
    lines = text.lstrip("\ufeff").rstrip("\r\n").splitlines()
    if (text.casefold().count(_WARNING.casefold()) != 1 or
            lines[0].casefold() != start.casefold() or lines[-1].casefold() != end.casefold()):
        raise ValueError("unrecognized Core Console cleanup warning")
    # Preserve the full, byte-exact transcript before publishing a recovery.
    with log.with_suffix(".native.log").open("xb") as native:
        native.write(raw)
    for delay in (0, .05, .15, .35, .65):
        if delay:
            time.sleep(delay)
        try:
            status = _remove_tail(path, folder_id)
            break
        except OSError as exc:
            if getattr(exc, "winerror", None) not in (5, 32, 33) or delay == .65:
                raise
    # Only the verified terminal diagnostic changes. Earlier errors stay intact.
    offset = raw.rindex(lines[-1].encode(codec))
    notice = f"{_MARKER} pid={pid} status={status} native_errno=13\r\n"
    stream.seek(offset)
    stream.write(notice.encode(codec))
    stream.truncate()
    return ConsoleResult(code, raw[:offset].decode(codec, errors="replace") + notice, pid, status)


def run_console(command, log, timeout=100):
    """Run a new process in the log's directory. Never reuse previous scratch."""
    if os.name != "nt" or Path(command[0]).name.casefold() != "accoreconsole.exe":
        raise ValueError("Requires Windows AutoCAD Core Console")
    log = Path(log).absolute()
    folder = log.with_name(log.stem + "-temp")
    folder.mkdir()
    folder_id = folder.lstat()
    env = dict(os.environ, TEMP=str(folder), TMP=str(folder))
    with log.open("x+b") as stream:
        with subprocess.Popen(command, cwd=log.parent, env=env, stdin=subprocess.DEVNULL,
                              stdout=stream, stderr=subprocess.STDOUT,
                              creationflags=subprocess.CREATE_NO_WINDOW) as child:
            try:
                code = child.wait(timeout=timeout)
            except BaseException:
                child.kill()
                child.wait()
                raise
        try:
            return _finish(stream, log, folder, folder_id, child.pid, code)
        except (OSError, ValueError) as exc:
            raise RuntimeError(f"Core Console cleanup unresolved (pid={child.pid}, exit={code}): "
                               f"{exc}. Inspect {log}") from exc
