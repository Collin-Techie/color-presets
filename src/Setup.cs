using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using Microsoft.Win32;

[assembly: AssemblyTitle("Color Presets Setup")]
[assembly: AssemblyProduct("Color Presets")]
[assembly: AssemblyDescription("Installs Color Presets for the current user")]
[assembly: AssemblyVersion("1.0.0.0")]

// Installs for the current user only, so no administrator rights are needed.
//   /S           install or uninstall without a window      /uninstall   remove the app
//   /startup     with /S: start with Windows                /root=DIR    testing: keep everything under DIR
static class Setup {
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
    const string App = "Color Presets", Exe = "ColorPresets.exe";
    static string root, dir, menu, desk, data, regName = "ColorPresets";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

    static string Special(Environment.SpecialFolder f) { return Environment.GetFolderPath(f); }
    static string AppArgs { get { return root == null ? "" : "--keep-old --data \"" + data + "\""; } }

    [STAThread]
    static int Main(string[] args) {
        root = args.Where(a => a.StartsWith("/root=")).Select(a => Path.GetFullPath(a.Substring(6))).FirstOrDefault();
        dir = Path.Combine(root ?? Special(Environment.SpecialFolder.LocalApplicationData), "Programs", App);
        data = Path.Combine(root ?? Special(Environment.SpecialFolder.ApplicationData), "ColorPresets");
        menu = Path.Combine(root ?? Special(Environment.SpecialFolder.Programs), App + ".lnk");
        desk = Path.Combine(root == null ? Special(Environment.SpecialFolder.DesktopDirectory) : Path.Combine(root, "Desktop"), App + ".lnk");
        if (root != null) { regName += "-Test"; Directory.CreateDirectory(Path.GetDirectoryName(desk)); }
        bool silent = args.Contains("/S"), remove = args.Contains("/uninstall");

        // The uninstaller can't delete itself while running, so it continues from a copy in the temp folder.
        string me = Assembly.GetExecutingAssembly().Location;
        if (remove && Path.GetDirectoryName(me).Equals(dir, StringComparison.OrdinalIgnoreCase)) {
            string tmp = Path.Combine(Path.GetTempPath(), "ColorPresets-Uninstall.exe");
            File.Copy(me, tmp, true);
            Process.Start(new ProcessStartInfo(tmp, string.Join(" ", args.Select(a => "\"" + a + "\"").ToArray())) { UseShellExecute = false });
            return 0;
        }
        try {
            if (silent) { if (remove) Uninstall(args.Contains("/wipe")); else Install(File.Exists(desk), args.Contains("/startup") || StartsWithWindows()); return 0; }
            return Show(remove);
        } catch (Exception e) {
            if (!silent) MessageBox.Show("Something went wrong: " + e.Message, App + " Setup", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    static int Show(bool remove) {
        Window w = (Window)XamlReader.Load(Assembly.GetExecutingAssembly().GetManifestResourceStream("setup.xaml"));
        TextBlock head = (TextBlock)w.FindName("Head"), info = (TextBlock)w.FindName("Info");
        CheckBox desktop = (CheckBox)w.FindName("Desktop"), startup = (CheckBox)w.FindName("Startup"), wipe = (CheckBox)w.FindName("Wipe");
        Button go = (Button)w.FindName("Go"), cancel = (Button)w.FindName("Cancel"); UIElement options = (UIElement)w.FindName("Options");
        bool update = File.Exists(Path.Combine(dir, Exe)), done = false;
        head.Text = remove ? "Uninstall Color Presets" : update ? "Update Color Presets" : "Install Color Presets";
        info.Text = remove ? "This removes the app and puts your normal colors back."
            : update ? "Your presets and keys are kept." : "Switch your screen colors with a hotkey. Needs an NVIDIA graphics card. It installs just for you, without administrator rights.";
        go.Content = remove ? "Uninstall" : update ? "Update" : "Install";
        if (update) { desktop.IsChecked = File.Exists(desk); startup.IsChecked = StartsWithWindows(); }
        desktop.Visibility = startup.Visibility = remove ? Visibility.Collapsed : Visibility.Visible;
        wipe.Visibility = remove ? Visibility.Visible : Visibility.Collapsed;
        System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        w.Icon = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        int dark = 1; DwmSetWindowAttribute(new WindowInteropHelper(w).EnsureHandle(), 20, ref dark, 4);
        cancel.Click += delegate { w.Close(); };
        go.Click += delegate {
            if (done) { if (!remove) Process.Start(Path.Combine(dir, Exe), AppArgs); w.Close(); return; }
            go.IsEnabled = false;
            try {
                if (remove) Uninstall(wipe.IsChecked == true); else Install(desktop.IsChecked == true, startup.IsChecked == true);
                done = true; options.Visibility = Visibility.Collapsed;
                head.Text = remove ? "Color Presets is uninstalled" : "Color Presets is ready";
                info.Text = remove ? "Your normal colors are back." : "Find it in the Start menu any time. The first preset, Normal, is copied from your NVIDIA Control Panel.";
                go.Content = remove ? "Close" : "Open Color Presets";
                cancel.Content = "Close"; cancel.Visibility = remove ? Visibility.Collapsed : Visibility.Visible;
            } catch (Exception e) { info.Text = "Something went wrong: " + e.Message; }
            go.IsEnabled = true;
        };
        new Application().Run(w);
        return 0;
    }

    static bool StartsWithWindows() {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(regName) != null;
    }

    // Asks running copies to put normal colors back and exit.
    static void CloseApp(bool carryPresets) {
        foreach (Process p in Process.GetProcessesByName("ColorPresets").Concat(Process.GetProcessesByName("ColorPresetsApp"))) {
            string path;
            try { path = p.MainModule.FileName; } catch { continue; }
            if (root != null && !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            string ini = Path.Combine(Path.GetDirectoryName(path), "presets.ini"), mine = Path.Combine(data, "presets.ini");
            Process.Start(path, ((File.Exists(ini) ? "" : AppArgs) + " --exit").Trim()).WaitForExit(5000);
            if (!p.WaitForExit(8000)) throw new Exception("Color Presets is still open. Exit it from the icon by the clock, then try again.");
            // A copy that was running from its own folder keeps its presets there. Bring them along.
            if (carryPresets && File.Exists(ini) && !File.Exists(mine)) { Directory.CreateDirectory(data); File.Copy(ini, mine); }
        }
    }

    static void Install(bool desktop, bool startup) {
        CloseApp(true);
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, Exe), un = Path.Combine(dir, "Uninstall.exe"), me = Assembly.GetExecutingAssembly().Location;
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Exe)) using (FileStream f = File.Create(exe)) s.CopyTo(f);
        File.Copy(me, un, true);
        Shortcut(menu, exe);
        if (desktop) Shortcut(desk, exe); else File.Delete(desk);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey)) {
            if (startup) k.SetValue(regName, ("\"" + exe + "\" --tray " + AppArgs).Trim()); else k.DeleteValue(regName, false);
        }
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey + regName)) {
            string extra = root == null ? "" : " \"/root=" + root + "\"";
            k.SetValue("DisplayName", App); k.SetValue("DisplayIcon", exe); k.SetValue("InstallLocation", dir);
            k.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
            k.SetValue("UninstallString", "\"" + un + "\" /uninstall" + extra); k.SetValue("QuietUninstallString", "\"" + un + "\" /uninstall /S" + extra);
            k.SetValue("EstimatedSize", (int)((new FileInfo(exe).Length + new FileInfo(un).Length) / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    static void Uninstall(bool wipe) {
        CloseApp(false);
        File.Delete(menu); File.Delete(desk);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue(regName, false);
        // Only our own files, in case someone keeps other things in the folder. The uninstaller may still be closing.
        foreach (string f in new string[] { Exe, "Uninstall.exe" }) {
            string p = Path.Combine(dir, f);
            for (int i = 0; ; i++) { try { File.Delete(p); break; } catch (Exception) { if (i == 30) throw; System.Threading.Thread.Sleep(100); } }
        }
        if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        if (wipe) {
            foreach (string f in new string[] { "presets.ini", "presets.ini.tmp", "original-colors.dat" }) { string p = Path.Combine(data, f); if (File.Exists(p)) File.Delete(p); }
            if (Directory.Exists(data) && !Directory.EnumerateFileSystemEntries(data).Any()) Directory.Delete(data);
        }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey + regName, false);
    }

    static void Shortcut(string lnk, string exe) {
        Type t = Type.GetTypeFromProgID("WScript.Shell"); object sh = Activator.CreateInstance(t);
        object s = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
        Action<string, string> set = (n, v) => s.GetType().InvokeMember(n, BindingFlags.SetProperty, null, s, new object[] { v });
        set("TargetPath", exe); set("WorkingDirectory", dir); set("Arguments", AppArgs); set("Description", "Color presets on hotkeys");
        s.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, s, null);
    }
}
