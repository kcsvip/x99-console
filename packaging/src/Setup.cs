// X99 控制台 安装程序（C# 5，.NET Framework 自带 csc 编译）
// 功能：解压载荷 → 建桌面/开始菜单/开机自启快捷方式 → 写卸载信息 → 可选立即运行
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Threading;

namespace LightDeckSetup
{
    static class Program
    {
        public const string AppName = "X99控制台";
        public const string AppTitle = "X99 控制台 · ARGB 灯效控制台";
        public const string AppExe = "X99控制台.exe";
        public const string UninstExe = "卸载X99控制台.exe";
        public const string AppVersion = "1.7.0";
        public const string Publisher = "自用 · 为本机精粤 X99M GAMING D3/ARGB 主板编写";
        public const string RegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\X99控制台";

        static string _psPath = Path.Combine(Environment.SystemDirectory,
            Path.Combine("WindowsPowerShell", Path.Combine("v1.0", "powershell.exe")));

        [STAThread]
        static void Main(string[] args)
        {
            // 静默安装（自动化测试/批量部署用）：
            //   X99控制台安装包.exe /S /D=D:\X99控制台 /AUTOSTART /NORUN
            if (args != null)
            {
                bool silent = false;
                string dir = DefaultDir();
                bool desktop = true, startMenu = true, autoStart = false, runAfter = true;
                foreach (string a in args)
                {
                    string u = a.ToUpperInvariant();
                    if (u == "/S" || u == "/SILENT") silent = true;
                    else if (a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) dir = a.Substring(3).Trim('"');
                    else if (u == "/NODESKTOP") desktop = false;
                    else if (u == "/NOSTARTMENU") startMenu = false;
                    else if (u == "/AUTOSTART") autoStart = true;
                    else if (u == "/NORUN") runAfter = false;
                }
                if (silent)
                {
                    try
                    {
                        Install(dir, desktop, startMenu, autoStart, runAfter);
                        Environment.Exit(0);
                    }
                    catch (Exception ex)
                    {
                        Environment.Exit(2);
                    }
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
        }

        public static string DefaultDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
        }

        public static void KillRunning()
        {
            foreach (string name in new string[] { "X99控制台", "X99硬件监控" })
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName(name))
                    {
                        try { p.Kill(); p.WaitForExit(2000); }
                        catch { }
                    }
                }
                catch { }
            }
        }

        static string OldDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "光控台");
        }

        static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src))
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(src))
                CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        // 旧版叫「光控台」，把它的 data（灯效配置 / 预设 / 场景 / 自动化）搬到新名字目录里
        public static void MigrateLegacy(string newDir)
        {
            try
            {
                string oldData = Path.Combine(OldDir(), "data");
                string newData = Path.Combine(newDir, "data");
                if (!Directory.Exists(oldData)) return;
                Directory.CreateDirectory(newData);
                foreach (string item in Directory.GetFileSystemEntries(oldData))
                {
                    string dest = Path.Combine(newData, Path.GetFileName(item));
                    if (Directory.Exists(item))
                    {
                        if (!Directory.Exists(dest)) CopyDir(item, dest);
                    }
                    else if (!File.Exists(dest))
                    {
                        File.Copy(item, dest);
                    }
                }
            }
            catch { }
        }

        // 清掉旧名字留下的快捷方式 / 自启项 / 注册信息 / 旧目录，避免开机同时跑两个版本
        public static void RemoveLegacy()
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("光控台"))
                {
                    try { p.Kill(); p.WaitForExit(2000); }
                    catch { }
                }
            }
            catch { }
            try
            {
                string desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "光控台.lnk");
                if (File.Exists(desktop)) File.Delete(desktop);
                string startup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "光控台.lnk");
                if (File.Exists(startup)) File.Delete(startup);
                string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "光控台");
                if (Directory.Exists(startDir)) Directory.Delete(startDir, true);
                Registry.CurrentUser.DeleteSubKeyTree(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\光控台", false);
                string old = OldDir();
                if (Directory.Exists(old)) Directory.Delete(old, true);
            }
            catch { }
        }

        // 覆盖安装前清掉旧版本运行时，避免残留的 PySide6 / shiboken6 / VC++ DLL
        // 与新打包的 Python 运行时冲突（旧 DLL 会被优先加载，导致 Shiboken 加载失败、启动即退）。
        // 只删运行时条目，data（灯效/键盘/鼠标/风扇/预设等用户配置）原样保留。
        public static void CleanRuntime(string dir)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                foreach (string d in new string[] { "_internal", "hwmon" })
                {
                    string p = Path.Combine(dir, d);
                    if (Directory.Exists(p)) Directory.Delete(p, true);
                }
            }
            catch { }
            try
            {
                foreach (string f in new string[] { AppExe, UninstExe })
                {
                    string p = Path.Combine(dir, f);
                    if (File.Exists(p)) File.Delete(p);
                }
            }
            catch { }
            // 根目录历史遗留的 VC++ / API-set 运行时 DLL（新版由 _internal 自带，根目录旧副本会被优先加载）
            try
            {
                foreach (string f in Directory.GetFiles(dir))
                {
                    string n = Path.GetFileName(f).ToLowerInvariant();
                    if (n.StartsWith("api-ms-win-") || n == "ucrtbase.dll"
                        || n == "vcruntime140.dll" || n == "vcruntime140_1.dll" || n == "msvcp140.dll")
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
        }

        public static void RunPowerShell(string script)        {
            string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            ProcessStartInfo psi = new ProcessStartInfo(_psPath,
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + enc);
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            Process p = Process.Start(psi);
            p.WaitForExit(60000);
        }

        static string Q(string s) { return "'" + s.Replace("'", "''") + "'"; }

        public static void MakeShortcut(string linkPath, string target, string arguments, string workDir, string icon)
        {
            string script =
                "$s = (New-Object -ComObject WScript.Shell).CreateShortcut(" + Q(linkPath) + "); " +
                "$s.TargetPath = " + Q(target) + "; " +
                "$s.WorkingDirectory = " + Q(workDir) + "; " +
                "$s.Description = " + Q(AppTitle) + "; ";
            if (arguments != null && arguments.Length > 0)
                script += "$s.Arguments = " + Q(arguments) + "; $s.WindowStyle = 7; ";
            if (icon != null && icon.Length > 0 && File.Exists(icon))
                script += "$s.IconLocation = " + Q(icon + ",0") + "; ";
            script += "$s.Save()";
            RunPowerShell(script);
        }

        public static void ExtractPayload(string dir)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("payload.zip"))
            {
                if (s == null) throw new Exception("安装包损坏：找不到内置载荷");
                Directory.CreateDirectory(dir);
                using (ZipArchive zip = new ZipArchive(s, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string dest = Path.Combine(dir, e.FullName.Replace('/', Path.DirectorySeparatorChar));
                        if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(dest); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        try
                        {
                            using (Stream src = e.Open())
                            using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write))
                            {
                                src.CopyTo(fs);
                            }
                        }
                        catch
                        {
                            // 个别文件被占用（比如高权限的硬件监控还在跑）不该让整次安装失败
                            // 下次打开程序时温度行会提示重新授权，主功能照常
                        }
                    }
                }
            }
        }

        public static long DirSizeKB(string dir)
        {
            long total = 0;
            try
            {
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
            }
            catch { }
            return total / 1024;
        }

        public static void WriteUninstallInfo(string dir)
        {
            RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKey);
            k.SetValue("DisplayName", AppTitle);
            k.SetValue("DisplayVersion", AppVersion);
            k.SetValue("Publisher", Publisher);
            k.SetValue("InstallLocation", dir);
            k.SetValue("DisplayIcon", Path.Combine(dir, AppExe) + ",0");
            k.SetValue("UninstallString", "\"" + Path.Combine(dir, UninstExe) + "\"");
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            k.SetValue("EstimatedSize", (int)Math.Min(DirSizeKB(dir), int.MaxValue), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.Close();
        }

        static void InstallHwMon(string dir)
        {
            // CPU 温度/主板温度/风扇转速靠内核驱动采集（hwmon\X99硬件监控.exe 常驻）。
            // 安装器本身是管理员就顺手把常驻任务注册好；否则留给主界面的「启用温度监控」按钮走 UAC。
            string hw = Path.Combine(dir, "hwmon\\X99硬件监控.exe");
            if (!File.Exists(hw)) return;
            bool admin = false;
            try
            {
                admin = new System.Security.Principal.WindowsPrincipal(
                    System.Security.Principal.WindowsIdentity.GetCurrent())
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return; }
            if (!admin) return;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(hw, "--install");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = Path.Combine(dir, "hwmon");
                using (Process p = Process.Start(psi)) { p.WaitForExit(4000); }
            }
            catch { }
        }

        public static void Install(string dir, bool desktop, bool startMenu, bool autoStart, bool runAfter)
        {
            KillRunning();
            MigrateLegacy(dir);
            RemoveLegacy();
            CleanRuntime(dir);
            ExtractPayload(dir);

            string exe = Path.Combine(dir, AppExe);
            string ico = Path.Combine(dir, AppExe);

            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
            string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
            string startLnk = Path.Combine(startDir, AppName + ".lnk");
            string startupLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), AppName + ".lnk");

            if (desktop) MakeShortcut(desktopLnk, exe, "", dir, ico);
            else if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

            if (startMenu)
            {
                Directory.CreateDirectory(startDir);
                MakeShortcut(startLnk, exe, "", dir, ico);
                MakeShortcut(Path.Combine(startDir, "卸载 X99 控制台.lnk"), Path.Combine(dir, UninstExe), "", dir, ico);
            }
            else if (Directory.Exists(startDir)) Directory.Delete(startDir, true);

            if (autoStart) MakeShortcut(startupLnk, exe, "--minimized", dir, ico);
            else if (File.Exists(startupLnk)) File.Delete(startupLnk);

            WriteUninstallInfo(dir);
            InstallHwMon(dir);

            if (runAfter)
            {
                try { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir }); }
                catch { }
            }
        }
    }

    // ---------------------------------------------------------------- 环境检测
    class EnvItem
    {
        public string Name;
        public string Value;
        public Color Tint;

        public EnvItem(string name, string value, Color tint)
        {
            Name = name;
            Value = value;
            Tint = tint;
        }
    }

    class SetupForm : Form
    {
        static readonly Color CText = Color.FromArgb(232, 239, 250);
        static readonly Color CMuted = Color.FromArgb(125, 139, 160);
        static readonly Color COk = Color.FromArgb(52, 211, 153);
        static readonly Color CWarn = Color.FromArgb(251, 191, 36);
        static readonly Color CBad = Color.FromArgb(239, 68, 68);
        static readonly Color CAccent = Color.FromArgb(34, 211, 238);
        static readonly Color CField = Color.FromArgb(28, 34, 46);
        static readonly Color CLine = Color.FromArgb(60, 72, 92);

        TextBox _path;
        CheckBox _desktop, _startMenu, _autoStart, _runAfter;
        Button _install, _browse, _cancel;
        Label _status;
        ProgressBar _bar;
        Panel _env;
        Label[] _envName = new Label[6];
        Label[] _envVal = new Label[6];
        LinkLabel _redetect;
        bool _busy;

        public SetupForm()
        {
            Text = Program.AppName + " 安装向导";
            ClientSize = new Size(620, 592);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 22, 30);
            ForeColor = CText;
            Font = new Font("Microsoft YaHei UI", 9f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Label title = new Label();
            title.Text = "X99 控制台";
            title.Font = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold);
            title.ForeColor = CAccent;
            title.SetBounds(28, 20, 320, 44);

            Label sub = new Label();
            sub.Text = "ARGB 灯效控制台 · 桌面客户端 + 托盘常驻 · v" + Program.AppVersion;
            sub.ForeColor = CMuted;
            sub.SetBounds(30, 64, 520, 20);

            Label sub2 = new Label();
            sub2.Text = "5 路 ARGB 5V3 排针 · 12 个软件特效 · 18 个硬件灯效 · 不需要浏览器、不需要厂家软件";
            sub2.ForeColor = CMuted;
            sub2.SetBounds(30, 86, 560, 20);

            Label envTitle = new Label();
            envTitle.Text = "环境检测";
            envTitle.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            envTitle.ForeColor = CAccent;
            envTitle.SetBounds(30, 116, 120, 20);

            _redetect = new LinkLabel();
            _redetect.Text = "重新检测";
            _redetect.LinkColor = CMuted;
            _redetect.ActiveLinkColor = CAccent;
            _redetect.LinkBehavior = LinkBehavior.HoverUnderline;
            _redetect.TextAlign = ContentAlignment.MiddleRight;
            _redetect.SetBounds(500, 116, 90, 20);
            _redetect.LinkClicked += delegate { RunDetect(); };

            _env = new Panel();
            _env.SetBounds(30, 140, 560, 180);
            _env.BackColor = Color.FromArgb(24, 29, 39);
            _env.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(48, 58, 76)))
                    e.Graphics.DrawRectangle(pen, 0, 0, _env.Width - 1, _env.Height - 1);
            };
            for (int i = 0; i < 6; i++)
            {
                _envName[i] = new Label();
                _envName[i].ForeColor = CMuted;
                _envName[i].SetBounds(14, 10 + i * 27, 88, 22);
                _envVal[i] = new Label();
                _envVal[i].ForeColor = CText;
                _envVal[i].AutoEllipsis = true;
                _envVal[i].SetBounds(108, 10 + i * 27, 440, 22);
                _env.Controls.Add(_envName[i]);
                _env.Controls.Add(_envVal[i]);
            }

            Label lblDir = new Label();
            lblDir.Text = "安装位置";
            lblDir.SetBounds(30, 332, 80, 22);

            _path = new TextBox();
            _path.Text = Program.DefaultDir();
            _path.SetBounds(30, 356, 440, 24);
            _path.BackColor = CField;
            _path.ForeColor = CText;
            _path.BorderStyle = BorderStyle.FixedSingle;

            _browse = new Button();
            _browse.Text = "浏览…";
            _browse.SetBounds(480, 355, 84, 26);
            _browse.FlatStyle = FlatStyle.Flat;
            _browse.FlatAppearance.BorderColor = CLine;
            _browse.BackColor = CField;
            _browse.ForeColor = Color.FromArgb(200, 214, 232);
            _browse.Cursor = Cursors.Hand;
            _browse.Click += delegate
            {
                FolderBrowserDialog d = new FolderBrowserDialog();
                d.Description = "选择安装目录";
                d.SelectedPath = _path.Text;
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    _path.Text = d.SelectedPath;
                    RunDetect();
                }
            };

            _desktop = MakeCheck("创建桌面快捷方式", true, 30, 392);
            _startMenu = MakeCheck("添加到开始菜单", true, 30, 418);
            _autoStart = MakeCheck("开机自动启动（登录后静默在托盘运行，按上次配置还原灯效）", false, 30, 444);
            _runAfter = MakeCheck("安装完成后立即运行", true, 30, 470);

            _bar = new ProgressBar();
            _bar.SetBounds(30, 506, 560, 6);
            _bar.Style = ProgressBarStyle.Marquee;
            _bar.MarqueeAnimationSpeed = 0;
            _bar.Visible = false;

            _status = new Label();
            _status.Text = "";
            _status.ForeColor = CMuted;
            _status.SetBounds(30, 514, 560, 20);

            _cancel = new Button();
            _cancel.Text = "退出";
            _cancel.SetBounds(400, 546, 84, 32);
            _cancel.FlatStyle = FlatStyle.Flat;
            _cancel.FlatAppearance.BorderColor = CLine;
            _cancel.BackColor = CField;
            _cancel.ForeColor = Color.FromArgb(200, 214, 232);
            _cancel.Cursor = Cursors.Hand;
            _cancel.Click += delegate { Close(); };

            _install = new Button();
            _install.Text = "开始安装";
            _install.SetBounds(492, 546, 116, 32);
            _install.FlatStyle = FlatStyle.Flat;
            _install.FlatAppearance.BorderColor = CAccent;
            _install.BackColor = Color.FromArgb(22, 60, 74);
            _install.ForeColor = Color.FromArgb(223, 246, 255);
            _install.Cursor = Cursors.Hand;
            _install.Click += delegate { DoInstall(); };

            Controls.AddRange(new Control[] { title, sub, sub2, envTitle, _redetect, _env,
                lblDir, _path, _browse, _desktop, _startMenu, _autoStart, _runAfter,
                _bar, _status, _cancel, _install });

            Shown += delegate { RunDetect(); };

            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (_busy) e.Cancel = true;
            };
        }

        CheckBox MakeCheck(string text, bool value, int x, int y)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.Checked = value;
            c.SetBounds(x, y, 560, 24);
            c.ForeColor = Color.FromArgb(200, 214, 232);
            return c;
        }

        // ------------------------------------------------------------ 环境检测
        void RunDetect()
        {
            _redetect.Enabled = false;
            for (int i = 0; i < 6; i++)
            {
                _envName[i].Text = "";
                _envVal[i].Text = "检测中…";
                _envVal[i].ForeColor = CMuted;
            }
            string dir = _path.Text.Trim();
            if (dir.Length == 0) dir = Program.DefaultDir();
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                EnvItem[] items = null;
                try { items = DetectEnv(dir); }
                catch { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        for (int i = 0; i < 6; i++)
                        {
                            if (items != null && i < items.Length && items[i] != null)
                            {
                                _envName[i].Text = items[i].Name;
                                _envVal[i].Text = items[i].Value;
                                _envVal[i].ForeColor = items[i].Tint;
                            }
                            else
                            {
                                _envName[i].Text = "";
                                _envVal[i].Text = "";
                            }
                        }
                        _redetect.Enabled = true;
                    });
                }
                catch { }
            });
        }

        static string CleanGpuName(string n)
        {
            if (n == null) return "";
            n = n.Replace("(R)", "").Replace("(TM)", "").Replace("(r)", "").Replace("(tm)", "");
            n = n.Replace("NVIDIA GeForce ", "").Replace("Gaming Graphics", "Graphics");
            n = n.Replace("  ", " ");
            return n.Trim();
        }

        static bool IsVirtualGpu(string n)
        {
            string l = n.ToLowerInvariant();
            string[] bad = new string[] { "virtual", "gameviewer", "remote display", "mirror",
                "displaylink", "parsec", "todesk", "sunlogin", "向日葵", "basic display", "indirect" };
            foreach (string b in bad)
                if (l.IndexOf(b) >= 0) return true;
            return false;
        }

        static EnvItem[] DetectEnv(string dir)
        {
            EnvItem[] r = new EnvItem[6];

            // ---- 1 操作系统
            string osName = "Windows";
            bool win11 = false;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        string product = k.GetValue("ProductName") as string;
                        string display = k.GetValue("DisplayVersion") as string;
                        string build = k.GetValue("CurrentBuildNumber") as string;
                        int b = 0;
                        if (build != null) int.TryParse(build, out b);
                        win11 = b >= 22000;
                        if (product != null && product.Length > 0)
                        {
                            osName = product;
                            if (win11) osName = osName.Replace("Windows 10", "Windows 11");
                        }
                        if (display != null && display.Length > 0) osName += " " + display;
                    }
                }
            }
            catch { }
            bool x64 = Environment.Is64BitOperatingSystem;
            r[0] = new EnvItem("系统", osName + (x64 ? " · 64 位" : " · 32 位"), x64 ? COk : CBad);

            // ---- 2 安装权限
            bool admin = false;
            try
            {
                admin = new System.Security.Principal.WindowsPrincipal(
                    System.Security.Principal.WindowsIdentity.GetCurrent())
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { }
            r[1] = admin
                ? new EnvItem("安装权限", "管理员 · 装完即可直接启用温度监控", COk)
                : new EnvItem("安装权限", "普通用户 · 装完首次启用温度监控会弹一次授权", CWarn);

            // ---- 3 显卡（显示适配器类注册表项；过滤虚拟显示器，避免长串拼接）
            string gpu = "";
            int gpuCount = 0;
            try
            {
                using (RegistryKey cls = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls != null)
                    {
                        foreach (string sub in cls.GetSubKeyNames())
                        {
                            if (sub.Length != 4) continue;
                            using (RegistryKey d = cls.OpenSubKey(sub))
                            {
                                if (d == null) continue;
                                string n = CleanGpuName(d.GetValue("DriverDesc") as string);
                                if (n.Length == 0) continue;
                                if (IsVirtualGpu(n)) continue;
                                gpuCount++;
                                if (gpu.Length == 0) gpu = n;
                            }
                        }
                    }
                }
            }
            catch { }
            if (gpuCount > 1) gpu += " 等 " + gpuCount + " 块";

            string gl = gpu.ToLowerInvariant();
            EnvItem gpuItem;
            if (gpu.Length == 0)
                gpuItem = new EnvItem("显卡", "未识别 · 不影响灯效，装好后可在系统监控页查看", CMuted);
            else if (gl.IndexOf("nvidia") >= 0 || gl.IndexOf("geforce") >= 0)
                gpuItem = new EnvItem("显卡", gpu + " · NVIDIA（nvidia-smi）", COk);
            else if (gl.IndexOf("intel") >= 0)
                gpuItem = new EnvItem("显卡", gpu + " · Intel（温度/风扇/功耗已支持）", COk);
            else if (gl.IndexOf("amd") >= 0 || gl.IndexOf("radeon") >= 0)
                gpuItem = new EnvItem("显卡", gpu + " · AMD（占用/显存可读，温度看驱动）", CWarn);
            else
                gpuItem = new EnvItem("显卡", gpu + " · 通用接口（占用/显存可读）", CWarn);
            r[2] = gpuItem;

            // ---- 4 主板
            string board = "";
            try
            {
                using (RegistryKey b = Registry.LocalMachine.OpenSubKey(
                    @"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    if (b != null)
                    {
                        string man = (b.GetValue("BaseBoardManufacturer") as string) ?? "";
                        string prod = (b.GetValue("BaseBoardProduct") as string) ?? "";
                        board = (man + " " + prod).Trim();
                    }
                }
            }
            catch { }

            string bl = board.ToLowerInvariant();
            bool boardOk = bl.IndexOf("x99") >= 0 || bl.IndexOf("jginyue") >= 0;
            EnvItem boardItem;
            if (board.Length == 0)
                boardItem = new EnvItem("主板", "未识别 · 灯效需要主板 5V3 ARGB 排针", CMuted);
            else if (boardOk)
                boardItem = new EnvItem("主板", board + " · 已适配", COk);
            else
                boardItem = new EnvItem("主板", board + " · 非精粤 X99，灯效可能不可用，监控照常", CWarn);
            r[3] = boardItem;

            // ---- 5 现有版本
            string ver = null;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Program.AppName))
                {
                    if (k != null) ver = k.GetValue("DisplayVersion") as string;
                }
            }
            catch { }
            r[4] = (ver == null || ver.Length == 0)
                ? new EnvItem("现有版本", "未安装 · 本次为全新安装", CMuted)
                : new EnvItem("现有版本", "已安装 v" + ver + " · 本次覆盖升级，配置保留", CWarn);

            // ---- 6 磁盘空间
            long free = 0;
            string drive = "C:\\";
            try
            {
                string full = Path.GetFullPath(dir);
                string root = Path.GetPathRoot(full);
                if (root != null && root.Length > 0) drive = root;
                free = new DriveInfo(drive).AvailableFreeSpace;
            }
            catch { }
            double gb = free / 1073741824.0;
            string freeTxt = drive + " 可用 " + gb.ToString("0.0") + " GB";
            Color freeTint = gb < 0.6 ? CBad : (gb < 1.5 ? CWarn : COk);
            if (gb < 1.5) freeTxt += " · 偏紧，建议留 2 GB 以上";
            r[5] = new EnvItem("磁盘空间", freeTxt, freeTint);

            return r;
        }

        // ------------------------------------------------------------ 安装
        void DoInstall()
        {
            string dir = _path.Text.Trim();
            if (dir.Length == 0)
            {
                MessageBox.Show(this, "请选择安装位置。", Program.AppName);
                return;
            }
            if (File.Exists(Path.Combine(dir, Program.AppExe)))
            {
                if (MessageBox.Show(this,
                        "这个位置已经安装了 " + Program.AppName + "，要覆盖升级吗？\n\n" +
                        "安装目录下的 data 文件夹（灯效、预设、风扇曲线、键盘灯配置）会原样保留。",
                        Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
            }
            _busy = true;
            _install.Enabled = false;
            _install.Text = "正在安装…";
            _cancel.Enabled = false;
            _bar.Visible = true;
            _bar.MarqueeAnimationSpeed = 30;
            _status.ForeColor = CMuted;
            _status.Text = "正在解压文件并创建快捷方式，请稍候…";
            Application.DoEvents();
            try
            {
                Program.Install(dir, _desktop.Checked, _startMenu.Checked, _autoStart.Checked, _runAfter.Checked);
                _bar.MarqueeAnimationSpeed = 0;
                _bar.Visible = false;
                _status.ForeColor = COk;
                _status.Text = "安装完成：" + dir;
                MessageBox.Show(this, "安装完成。\n\n" +
                    "双击桌面的「X99 控制台」，或从开始菜单启动。\n" +
                    "窗口右上角 × 只是收进托盘；要退出用托盘右键「退出程序」。\n\n" +
                    "装好后可在「硬件与控制」页启用温度监控；界面底部可以直接勾选/取消「开机自启」。",
                    Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            }
            catch
            {
                _bar.MarqueeAnimationSpeed = 0;
                _bar.Visible = false;
                _busy = false;
                _install.Enabled = true;
                _cancel.Enabled = true;
                _install.Text = "开始安装";
                _status.ForeColor = CBad;
                _status.Text = "安装失败：文件被占用或没有写入权限，关闭杀毒软件后重试。";
            }
        }
    }
}
