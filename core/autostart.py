# -*- coding: utf-8 -*-
"""
开机自启：在用户的「启动」文件夹里放 / 删一个 X99控制台.lnk

- 源码运行：目标是无控制台的 pythonw + client_qt.py
- 安装包运行（PyInstaller 打包后）：目标就是程序自己，不带参数
- v1.7.3 起不再带 --minimized：登录后直接把主界面显示出来，
  之前静默进托盘、Windows 11 又把托盘图标折叠进溢出区，用户会以为程序没起来
"""

import os
import subprocess
import sys

LNK_NAME = "X99控制台.lnk"

PS = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"),
                  "System32", "WindowsPowerShell", "v1.0", "powershell.exe")


def startup_dir():
    base = os.environ.get("APPDATA") or os.path.expanduser(r"~\AppData\Roaming")
    return os.path.join(base, "Microsoft", "Windows", "Start Menu", "Programs", "Startup")


def lnk_path():
    return os.path.join(startup_dir(), LNK_NAME)


def is_enabled():
    return os.path.isfile(lnk_path())


def _project_root():
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def _target():
    """返回 (可执行文件, 参数, 工作目录, 图标)"""
    exe = sys.executable
    root = _project_root()
    res = getattr(sys, "_MEIPASS", root) if getattr(sys, "frozen", False) else root
    ico = os.path.join(res, "assets", "tray.ico")

    if getattr(sys, "frozen", False):
        return exe, "", os.path.dirname(exe), ico

    pyw = exe
    if pyw.lower().endswith("python.exe"):
        cand = pyw[:-len("python.exe")] + "pythonw.exe"
        if os.path.isfile(cand):
            pyw = cand
    return pyw, '"%s"' % os.path.join(root, "client_qt.py"), root, ico


def _ps_quote(s):
    return "'" + s.replace("'", "''") + "'"


def enable():
    exe, args, workdir, ico = _target()
    d = startup_dir()
    os.makedirs(d, exist_ok=True)
    link = lnk_path()

    # 一律用常规窗口启动（1）：v1.7.3 起开机要看见主界面。
    # 注意源码模式的 args 是 client_qt.py 的脚本路径，不是"静默"参数，别拿它判断窗口样式。
    style = 1
    script = (
        "$s = (New-Object -ComObject WScript.Shell).CreateShortcut(%s); "
        "$s.TargetPath = %s; $s.Arguments = %s; $s.WorkingDirectory = %s; "
        "$s.WindowStyle = %d; $s.Description = 'X99 控制台 · ARGB'; "
    ) % (_ps_quote(link), _ps_quote(exe), _ps_quote(args), _ps_quote(workdir), style)
    if os.path.isfile(ico):
        script += "$s.IconLocation = %s; " % _ps_quote(ico + ",0")
    script += "$s.Save()"

    flags = 0x08000000  # CREATE_NO_WINDOW
    proc = subprocess.run([PS, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                           "-Command", script],
                          capture_output=True, creationflags=flags)
    ok = os.path.isfile(link)
    msg = "已开启开机自启" if ok else ("开启失败：" + (proc.stderr or b"").decode("utf-8", "ignore")[:200])
    return {"ok": ok, "enabled": is_enabled(), "message": msg}


def disable():
    link = lnk_path()
    try:
        if os.path.isfile(link):
            os.remove(link)
        ok = not os.path.isfile(link)
        return {"ok": ok, "enabled": is_enabled(), "message": "已关闭开机自启" if ok else "关闭失败"}
    except Exception as e:
        return {"ok": False, "enabled": is_enabled(), "message": "关闭失败：%s" % e}


def set_enabled(on):
    return enable() if on else disable()


def state():
    return {"enabled": is_enabled(), "path": lnk_path()}


def ensure_current():
    """旧版自启项带 --minimized（开机只出托盘），这里就地重写成新参数。

    只在确实还是旧写法时才动：参数含 --minimized，或参数为空但窗口样式仍是
    7（最小化）。避免每次启动都去写一遍启动文件夹。
    """
    link = lnk_path()
    if not os.path.isfile(link):
        return False
    try:
        script = ('$s = (New-Object -ComObject WScript.Shell).CreateShortcut(%s); '
                  '$a = $s.Arguments; $w = $s.WindowStyle; '
                  'Write-Output "ARG=$a"; Write-Output "STY=$w"') % _ps_quote(link)
        proc = subprocess.run([PS, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                               "-Command", script],
                              capture_output=True, creationflags=0x08000000)
        out = (proc.stdout or b"").decode("utf-8", "ignore")
        args = style = ""
        for line in out.splitlines():
            line = line.strip()
            if line.startswith("ARG="):
                args = line[4:].strip()
            elif line.startswith("STY="):
                style = line[4:].strip()
        if "--minimized" in args or (not args and style == "7"):
            enable()
            return True
        # 安装版的自启项不该带任何参数；带上了就说明是别的运行方式留下的，重写之
        if getattr(sys, "frozen", False) and args.strip():
            enable()
            return True
    except Exception:
        pass
    return False
