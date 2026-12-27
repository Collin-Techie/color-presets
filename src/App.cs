using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("Color Presets")]
[assembly: AssemblyProduct("Color Presets")]
[assembly: AssemblyDescription("Color presets on hotkeys for NVIDIA graphics cards")]
[assembly: AssemblyVersion("1.0.0.0")]

class Preset : INotifyPropertyChanged {
    public event PropertyChangedEventHandler PropertyChanged;
    void Changed(string n) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(n)); }
    string name = "", hotkey = "";
    public string Name { get { return name; } set { name = value; Changed("Name"); } }
    public string Hotkey { get { return hotkey; } set { hotkey = value; Changed("KeyText"); } }
    public string KeyText { get { return hotkey == "" ? "No key set" : Keys.Pretty(hotkey); } }
    public bool Original;      // the "Normal" preset: always first, can't be deleted
    public double[] First;     // Normal only: the control panel values it started from
    // Brightness, Contrast, Gamma, Vibrance, Hue
    public double[] V = (double[])Defaults.Clone();
    public static readonly string[] Names = { "Brightness", "Contrast", "Gamma", "Digital vibrance", "Hue" };
    public static readonly string[] IniNames = { "Brightness", "Contrast", "Gamma", "Vibrance", "Hue" };
    public static readonly double[] Defaults = { 50, 50, 1, 50, 0 };
    public static readonly double[] Min = { 0, 0, 0.3, 0, 0 };
    public static readonly double[] Max = { 100, 100, 2.8, 100, 359 };
    public static double Clamp(int i, double v) { v = Math.Max(Min[i], Math.Min(Max[i], v)); return i < 2 ? Math.Round(v / 2.5) * 2.5 : Math.Round(v, i == 2 ? 2 : 0); }
}

static class Keys {
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint c, uint t);

    // Mouse buttons use their virtual-key codes: 4 middle, 5 and 6 side buttons.
    public static bool Parse(string s, out uint mods, out uint vk) {
        mods = 0; vk = 0;
        foreach (string part in s.Split('+')) {
            string t = part.Trim(), low = t.ToLowerInvariant();
            if (low == "alt") mods |= 1;
            else if (low == "ctrl") mods |= 2;
            else if (low == "shift") mods |= 4;
            else if (low == "win") mods |= 8;
            else {
                if (t.Length == 1 && char.IsDigit(t[0])) t = "D" + t;
                WF.Keys k;
                if (t == "" || !Enum.TryParse<WF.Keys>(t, true, out k)) return false;
                vk = (uint)k & 0xFFFF;
            }
        }
        return vk != 0;
    }
    public static bool IsMouse(uint vk) { return vk >= 4 && vk <= 6; }
    public static string Format(uint mods, uint vk) {
        return ((mods & 2) != 0 ? "Ctrl+" : "") + ((mods & 1) != 0 ? "Alt+" : "") + ((mods & 4) != 0 ? "Shift+" : "") + ((mods & 8) != 0 ? "Win+" : "") + (WF.Keys)vk;
    }
    public static string Pretty(string s) {
        uint m, vk;
        if (!Parse(s, out m, out vk)) return s;
        string k;
        if (vk >= 0x30 && vk <= 0x39) k = ((char)vk).ToString();
        else if (vk >= 0x60 && vk <= 0x69) k = "Num " + (vk - 0x60);
        else if (vk == 4) k = "Middle mouse"; else if (vk == 5) k = "Mouse 4"; else if (vk == 6) k = "Mouse 5";
        else if (vk == 0x21) k = "Page Up"; else if (vk == 0x22) k = "Page Down";
        else if (vk == 0x14) k = "Caps Lock"; else if (vk == 0x0D) k = "Enter"; else if (vk == 8) k = "Backspace";
        else if (vk >= 0xBA && vk <= 0xE2 && (MapVirtualKey(vk, 2) & 0xFFFF) > 32) k = ((char)(MapVirtualKey(vk, 2) & 0xFFFF)).ToString();
        else k = ((WF.Keys)vk).ToString();
        string full = Format(m, vk);
        return full.Substring(0, full.Length - ((WF.Keys)vk).ToString().Length).Replace("+", " + ") + k;
    }
}

// Digital vibrance and hue through the NVIDIA driver (undocumented NvAPI calls).
static class Nv {
    [StructLayout(LayoutKind.Sequential)] struct Dvc { public uint Version; public int Current, Min, Max, Default; }
    [StructLayout(LayoutKind.Sequential)] struct HueInfo { public uint Version; public int Current, Default; }
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int HandleFn([MarshalAs(UnmanagedType.LPStr)] string name, out IntPtr h);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DvcFn(IntPtr h, uint output, ref Dvc d);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetHueFn(IntPtr h, uint output, ref HueInfo d);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetHueFn(IntPtr h, uint output, int angle);
    static HandleFn getHandle; static DvcFn getDvc, setDvc; static GetHueFn getHue; static SetHueFn setHue;

    static T Fn<T>(uint id) where T : class {
        IntPtr p = Query(id);
        if (p == IntPtr.Zero) throw new Exception("driver call missing");
        return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
    }
    public static bool Init() {
        try {
            if (Fn<InitFn>(0x0150E828)() != 0) return false;
            getHandle = Fn<HandleFn>(0x35C29134);
            getDvc = Fn<DvcFn>(0x0E45002D); setDvc = Fn<DvcFn>(0x4A82C2B1);
            getHue = Fn<GetHueFn>(0x95B64341); setHue = Fn<SetHueFn>(0xF5A0F22C);
            return true;
        } catch { return false; }
    }
    static bool Open(string dev, out IntPtr h) { h = IntPtr.Zero; return setHue != null && getHandle(dev, out h) == 0; }
    static bool Read(IntPtr h, out Dvc d) { d = new Dvc(); d.Version = (uint)Marshal.SizeOf(typeof(Dvc)) | (1u << 16); return getDvc(h, 0, ref d) == 0; }
    public static int GetVib(string dev) { IntPtr h; Dvc d; return Open(dev, out h) && Read(h, out d) ? d.Current : -1; }
    public static int GetHue(string dev) {
        IntPtr h; HueInfo d = new HueInfo(); d.Version = (uint)Marshal.SizeOf(typeof(HueInfo)) | (1u << 16);
        return Open(dev, out h) && getHue(h, 0, ref d) == 0 ? d.Current : -1;
    }
    public static bool SetVib(string dev, int v) {
        IntPtr h; Dvc d;
        if (!Open(dev, out h) || !Read(h, out d)) return false;
        v = Math.Max(d.Min, Math.Min(d.Max, v));
        if (d.Current == v) return true;
        d.Current = v; return setDvc(h, 0, ref d) == 0;
    }
    public static bool SetHue(string dev, int v) {
        IntPtr h;
        if (GetHue(dev) == v) return true;
        return Open(dev, out h) && setHue(h, 0, v) == 0;
    }
}

// Brightness, contrast and gamma through the display's gamma ramp.
static class Ramp {
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDC(string drv, string dev, string o, IntPtr i);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] r);
    [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr dc, [In] ushort[] r);
    public static ushort[] Get(string dev) {
        IntPtr dc = CreateDC(null, dev, null, IntPtr.Zero);
        try { ushort[] r = new ushort[768]; return GetDeviceGammaRamp(dc, r) ? r : null; } finally { DeleteDC(dc); }
    }
    public static bool Set(string dev, ushort[] r) {
        IntPtr dc = CreateDC(null, dev, null, IntPtr.Zero);
        try { return SetDeviceGammaRamp(dc, r); } finally { DeleteDC(dc); }
    }
    // Same curve shape as the control panel sliders. raw is the panel's nine values: brightness, contrast, gamma for red, green, blue.
    public static ushort[] Build(int[] raw, double strength) {
        ushort[] r = new ushort[768];
        for (int c = 0; c < 3; c++) {
            double bri = (raw[c] - 100) / 20.0, con = (raw[c + 3] - 100) / 20.0, gamma = Math.Max(0.3, raw[c + 6] / 100.0);
            double offset = con > 0 ? con * -25.4 : con * -32, range = 255 + offset * 2;
            offset += bri * range / 5;
            for (int i = 0; i < 256; i++) {
                double x = i / 255.0, v = Math.Pow(Math.Max(0, Math.Min(1, (i + offset) / range)), 1 / gamma);
                r[c * 256 + i] = (ushort)Math.Round((x + (v - x) * strength) * 65535);
            }
        }
        return r;
    }
    // Windows refuses very extreme curves, so ease off until it accepts one. Returns the strength used.
    public static double Apply(string dev, int[] raw) {
        for (int s = 20; s > 0; s--) if (Set(dev, Build(raw, s / 20.0))) return s / 20.0;
        return 0;
    }
}

// The values NVIDIA Control Panel saves for its own sliders, one registry key per monitor.
static class Panel_ {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Dev { public int cb; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Str; public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ID; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string d, uint i, ref Dev o, uint f);
    const int First = 3538946;   // then brightness, contrast, gamma, each for red, green and blue
    static readonly Dictionary<string, string> paths = new Dictionary<string, string>();

    static readonly Dictionary<string, string> names = new Dictionary<string, string>();

    public static void Forget() { paths.Clear(); names.Clear(); ids.Clear(); }

    // Stays the same for a monitor on the same port, unlike Windows' DISPLAY1, DISPLAY2 numbering.
    static readonly Dictionary<string, string> ids = new Dictionary<string, string>();
    public static string Id(string dev) {
        string id;
        if (ids.TryGetValue(dev, out id)) return id;
        Dev d = new Dev(); d.cb = Marshal.SizeOf(typeof(Dev));
        string[] p = EnumDisplayDevices(dev, 0, ref d, 1) ? d.ID.Split('#') : new string[0];
        return ids[dev] = p.Length > 2 ? p[1] + "#" + p[2] : dev;
    }
    // The model name stored in the monitor, such as "VG270U Z1".
    public static string Name(string dev) {
        KeyPath(dev); string n;
        return names.TryGetValue(dev, out n) ? n : "Display " + dev.Substring(dev.LastIndexOf('Y') + 1);
    }

    // NVIDIA names each monitor's key after the CRC32 of its EDID.
    static string KeyPath(string dev) {
        string path;
        if (paths.TryGetValue(dev, out path)) return path;
        path = null;
        try {
            Dev d = new Dev(); d.cb = Marshal.SizeOf(typeof(Dev));
            if (EnumDisplayDevices(dev, 0, ref d, 1)) {
                string[] p = d.ID.Split('#');
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + p[1] + "\\" + p[2] + @"\Device Parameters")) {
                    byte[] edid = k == null ? null : k.GetValue("EDID") as byte[];
                    if (edid != null) {
                        for (int a = 54; a + 18 <= 126 && a + 18 <= edid.Length; a += 18)
                            if (edid[a] == 0 && edid[a + 1] == 0 && edid[a + 3] == 0xFC) {
                                string n = Encoding.ASCII.GetString(edid, a + 5, 13).Split('\n')[0].Trim();
                                if (n != "") names[dev] = n;
                            }
                        uint c = 0xFFFFFFFF;
                        foreach (byte b in edid) { c ^= b; for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1; }
                        path = @"Software\NVIDIA Corporation\Global\NVTweak\Devices\" + ~c + @"-0\Color";
                    }
                }
            }
        } catch { }
        paths[dev] = path; return path;
    }

    // Nine raw values, or null if the panel has never saved any for this monitor.
    public static int[] Read(string dev) {
        try {
            string p = KeyPath(dev); if (p == null) return null;
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(p)) {
                if (k == null) return null;
                int[] v = new int[9];
                for (int i = 0; i < 9; i++) { object o = k.GetValue((First + i).ToString()); if (!(o is int)) return null; v[i] = (int)o; }
                return v;
            }
        } catch { return null; }
    }
    public static bool Write(string dev, int[] v) {
        try {
            string p = KeyPath(dev); if (p == null) return false;
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(p)) {
                for (int i = 0; i < 9; i++) {
                    if (v == null) k.DeleteValue((First + i).ToString(), false);
                    else k.SetValue((First + i).ToString(), v[i], Microsoft.Win32.RegistryValueKind.DWord);
                }
                if (v == null) k.DeleteValue("NvCplGammaSet", false); else k.SetValue("NvCplGammaSet", 1, Microsoft.Win32.RegistryValueKind.DWord);
            }
            return true;
        } catch { return false; }
    }
    // The panel stores 0-100% as 80-120, so its sliders move in steps of 2.5%.
    public static int[] FromPreset(double[] p) {
        int b = (int)Math.Round(80 + p[0] * 0.4), c = (int)Math.Round(80 + p[1] * 0.4), g = (int)Math.Round(p[2] * 100);
        return new int[] { b, b, b, c, c, c, g, g, g };
    }
    public static double[] ToPreset(int[] raw, int vib, int hue) {
        double[] v = (double[])Preset.Defaults.Clone();
        if (raw != null) { v[0] = (raw[0] - 80) * 2.5; v[1] = (raw[3] - 80) * 2.5; v[2] = raw[6] / 100.0; }
        if (vib >= 0) v[3] = vib;
        if (hue >= 0) v[4] = hue;
        for (int i = 0; i < 5; i++) v[i] = Preset.Clamp(i, v[i]);
        return v;
    }
}

class Main_ {
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);

    static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
    // Settings live in the user's own profile, unless a presets.ini sits next to the app.
    static string DataDir = File.Exists(Path.Combine(Dir, "presets.ini")) ? Dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ColorPresets");
    static string Ini { get { return Path.Combine(DataDir, "presets.ini"); } }
    // Holds your usual colors while running, so a crash can't lose them.
    static string Backup { get { return Path.Combine(DataDir, "original-colors.dat"); } }

    class Orig { public ushort[] Ramp; public int Vib, Hue; public int[] Panel; }
    readonly Dictionary<string, Orig> orig = new Dictionary<string, Orig>();
    readonly ObservableCollection<Preset> presets = new ObservableCollection<Preset>();
    readonly Window win; readonly IntPtr hwnd;
    readonly ListBox list; readonly TextBox nameBox; readonly Button keyBtn, keyClear, del, reset, dup; readonly TextBlock status;
    readonly ComboBox monList;
    // target is what the user picked: "primary", "all" or a monitor id. home is the monitor Normal belongs to right now.
    string target = "primary", home = "", normalFor = "";
    readonly Dictionary<string, double[]> firsts = new Dictionary<string, double[]>();   // "Back to original" values of other monitors
    readonly Slider[] sliders = new Slider[5]; readonly TextBox[] boxes = new TextBox[5];
    readonly WF.NotifyIcon tray = new WF.NotifyIcon();
    readonly DispatcherTimer applyTimer, saveTimer, mouseTimer, displayTimer;
    readonly bool nv;
    Preset active; bool loading, capturing, quitting, trayTipShown;
    int registered;
    readonly bool[] mouseDown = new bool[7];

    static DispatcherTimer Timer(int ms, Action a, bool once) {
        DispatcherTimer t = new DispatcherTimer(DispatcherPriority.Normal); t.Interval = TimeSpan.FromMilliseconds(ms);
        t.Tick += delegate { if (once) t.Stop(); a(); };
        return t;
    }

    Main_(EventWaitHandle show, EventWaitHandle quit, bool hidden) {
        nv = Nv.Init();
        bool crashed = File.Exists(Backup);
        SaveOriginals();
        win = (Window)XamlReader.Load(Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml"));
        list = (ListBox)win.FindName("List"); nameBox = (TextBox)win.FindName("NameBox");
        keyBtn = (Button)win.FindName("KeyBtn"); keyClear = (Button)win.FindName("KeyClear");
        del = (Button)win.FindName("Del"); reset = (Button)win.FindName("Reset"); dup = (Button)win.FindName("Dup");
        status = (TextBlock)win.FindName("Status");
        monList = (ComboBox)win.FindName("Monitors");
        UniformGrid_Build((Panel)win.FindName("Sliders"));

        System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        win.Icon = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        tray.Icon = ico; tray.Text = "Color Presets"; tray.Visible = true;
        tray.MouseClick += delegate(object s, WF.MouseEventArgs e) { if (e.Button == WF.MouseButtons.Left) ShowWindow(); };

        hwnd = new WindowInteropHelper(win).EnsureHandle();
        int dark = 1; DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
        HwndSource.FromHwnd(hwnd).AddHook(Hook);

        applyTimer = Timer(30, delegate { Apply(); }, true);
        saveTimer = Timer(500, Save, true);
        displayTimer = Timer(1000, delegate { Panel_.Forget(); SaveOriginals(); SetHome(false); FillMonitors(); RestoreOthers(); Apply(); }, true);
        mouseTimer = Timer(20, PollMouse, false);
        Timer(300, delegate { if (quit.WaitOne(0)) Quit(); else if (show.WaitOne(0)) ShowWindow(); }, false).Start();

        Load(); SetHome(!crashed); ImportNormal(presets[0], crashed); FillMonitors();
        list.ItemsSource = presets;
        list.SelectionChanged += delegate { if (!loading && list.SelectedItem != null) Activate((Preset)list.SelectedItem); };
        nameBox.TextChanged += delegate { if (!loading) { active.Name = nameBox.Text; Dirty(); } };
        nameBox.LostKeyboardFocus += delegate { if (nameBox.Text.Trim() == "") nameBox.Text = "Unnamed"; };
        nameBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) Keyboard.ClearFocus(); };
        ((Button)win.FindName("Add")).Click += delegate { AddPreset(new Preset(), "New preset"); };
        dup.Click += delegate { Preset p = new Preset(); p.V = (double[])active.V.Clone(); AddPreset(p, active.Name + " copy"); };
        reset.Click += delegate { active.V = (double[])(active.Original ? active.First : Preset.Defaults).Clone(); ShowActive(); Apply(); Dirty(); };
        del.Click += delegate { Delete(); };
        keyClear.Click += delegate { active.Hotkey = ""; ShowActive(); RegisterKeys(); Dirty(); Say("Key cleared."); };
        keyBtn.Click += delegate { StartCapture(); };
        monList.SelectionChanged += delegate {
            if (loading || monList.SelectedItem == null) return;
            FollowPanel();
            target = (string)((ComboBoxItem)monList.SelectedItem).Tag;
            SetHome(false); RestoreOthers(); ShowActive(); Apply(); Dirty();
            Say("Presets now change " + (target == "all" ? "all monitors." : Panel_.Name(home) + "."));
        };
        win.PreviewKeyDown += CaptureKey;
        win.PreviewMouseDown += CaptureMouse;
        win.Deactivated += delegate { if (capturing) EndCapture(null); };
        win.Closing += delegate(object s, CancelEventArgs e) {
            if (quitting) return;
            e.Cancel = true; Keyboard.ClearFocus(); win.Hide();
            if (!trayTipShown) { trayTipShown = true; tray.ShowBalloonTip(4000, "Color Presets is still running", "Your keys keep working. To quit, right-click this icon and choose Exit.", WF.ToolTipIcon.Info); }
        };
        Microsoft.Win32.SystemEvents.SessionEnding += delegate { FollowPanel(); active = presets[0]; Apply(); Save(); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += delegate { win.Dispatcher.BeginInvoke(new Action(delegate { displayTimer.Stop(); displayTimer.Start(); })); };

        Activate(presets[0]);
        Say(nv ? "Click a preset to use it. Changes show on screen right away and save by themselves." : "NVIDIA driver not reachable, so digital vibrance and hue are off.");
        RegisterKeys();
        if (!hidden) win.Show();
    }

    void UniformGrid_Build(Panel panel) {
        for (int n = 0; n < 5; n++) {
            int i = n;
            Grid g = new Grid();
            foreach (double w in new double[] { 130, 0, 78 }) { ColumnDefinition c = new ColumnDefinition(); c.Width = w == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w); g.ColumnDefinitions.Add(c); }
            TextBlock t = new TextBlock(); t.Text = Preset.Names[i]; t.VerticalAlignment = VerticalAlignment.Center;
            Slider s = new Slider(); s.Minimum = Preset.Min[i]; s.Maximum = Preset.Max[i];
            s.TickFrequency = i < 2 ? 2.5 : i == 2 ? 0.01 : 1; s.IsSnapToTickEnabled = true; s.SmallChange = s.TickFrequency; s.LargeChange = i == 2 ? 0.1 : 5;
            AutomationProperties.SetName(s, Preset.Names[i]);
            TextBox b = new TextBox(); b.Margin = new Thickness(18, 0, 0, 0); b.Height = 34; b.TextAlignment = TextAlignment.Right; b.MaxLength = 5;
            AutomationProperties.SetName(b, Preset.Names[i] + " value");
            Grid.SetColumn(s, 1); Grid.SetColumn(b, 2);
            g.Children.Add(t); g.Children.Add(s); g.Children.Add(b); panel.Children.Add(g);
            sliders[i] = s; boxes[i] = b;
            if (i > 2) g.IsEnabled = nv;
            s.ValueChanged += delegate { if (!loading) SetValue(i, s.Value); };
            Action commit = delegate {
                double v;
                if (double.TryParse(b.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v)) SetValue(i, v);
                b.Text = Show(i, active.V[i]);
            };
            b.LostKeyboardFocus += delegate { commit(); };
            b.KeyDown += delegate(object o, KeyEventArgs e) { if (e.Key == Key.Enter) { commit(); b.SelectAll(); } };
        }
    }
    static string Show(int i, double v) { return v.ToString(i == 2 ? "0.00" : "0.#", CultureInfo.InvariantCulture); }

    void SetValue(int i, double v) {
        v = Preset.Clamp(i, v);
        if (active.V[i] == v) return;
        active.V[i] = v;
        loading = true; sliders[i].Value = v; loading = false;
        boxes[i].Text = Show(i, v);
        if (!applyTimer.IsEnabled) applyTimer.Start();
        Dirty();
    }

    void Say(string m) { status.Text = m; }
    void Dirty() { saveTimer.Stop(); saveTimer.Start(); }
    void ShowWindow() { win.Show(); if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal; win.Activate(); }

    void Activate(Preset p) {
        FollowPanel();
        if (active != p) Keyboard.ClearFocus();   // commits a value still being typed
        active = p;
        loading = true; list.SelectedItem = p; loading = false;
        list.ScrollIntoView(p);
        ShowActive(); Say(""); Apply();
        string t = "Color Presets: " + p.Name; tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
    }

    void ShowActive() {
        loading = true;
        nameBox.Text = active.Name; keyBtn.Content = active.KeyText;
        for (int i = 0; i < 5; i++) { sliders[i].Value = active.V[i]; boxes[i].Text = Show(i, active.V[i]); }
        loading = false;
        bool o = active.Original;
        reset.Content = o ? "Back to original" : "Reset sliders";
        reset.ToolTip = o ? "Go back to the control panel colors this preset started from" : null;
        del.IsEnabled = !o; keyClear.IsEnabled = active.Hotkey != "";
    }

    void AddPreset(Preset p, string name) {
        string n = name; int i = 2;
        while (presets.Any(x => x.Name == n)) n = name + " " + i++;
        p.Name = n.Length > 40 ? n.Substring(0, 40) : n;
        presets.Add(p); Activate(p); Dirty();
        nameBox.Focus(); nameBox.SelectAll();
        Say("Name it, click the Key button to choose a key, then move the sliders.");
    }

    void Delete() {
        if (active.Original) return;
        if (MessageBox.Show(win, "Delete the preset \"" + active.Name + "\"?", "Color Presets", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Preset p = active; Activate(presets[0]);
        presets.Remove(p); RegisterKeys(); Dirty();
        Say("Deleted " + p.Name + ". " + presets[0].Name + " is on now.");
    }

    // ---- colors ----
    void Apply() {
        applyTimer.Stop();
        double strength = 1;
        if (active.Original) RestoreOthers();   // Normal belongs to one monitor; the others go back to their own colors
        foreach (WF.Screen s in WF.Screen.AllScreens)
            if (s.DeviceName == home || (target == "all" && !active.Original)) strength = Math.Min(strength, PutOn(s.DeviceName, active));
        const string lim = "Windows limits how extreme brightness, contrast and gamma can go. ";
        if (strength == 0) Say(lim + "It refused these values.");
        else if (strength < 1) Say(lim + "Showing the closest it allows.");
        else if (status.Text.StartsWith(lim)) Say("");
    }

    int[] lastRaw; int lastVib, lastHue;   // what we last put on the home monitor

    double PutOn(string d, Preset p) {
        double strength = 1;
        int[] raw = Panel_.FromPreset(p.V); Orig o; orig.TryGetValue(Panel_.Id(d), out o);
        bool colorsUntouched = p.Original && o != null && raw.SequenceEqual(Panel_.FromPreset(Panel_.ToPreset(o.Panel, -1, -1)));
        if (colorsUntouched && o.Panel != null) raw = o.Panel;   // keeps separate red, green and blue settings
        if (colorsUntouched && raw.All(x => x == 100)) {
            Ramp.Set(d, o.Ramp); Panel_.Write(d, o.Panel);       // nothing set in the panel: keep any calibration that was loaded
            if (d == home) lastRaw = o.Panel;
        } else {
            strength = Ramp.Apply(d, raw); Panel_.Write(d, raw);
            if (d == home) lastRaw = raw;
        }
        if (nv) { Nv.SetVib(d, (int)p.V[3]); Nv.SetHue(d, (int)p.V[4]); }
        if (d == home) { lastVib = (int)p.V[3]; lastHue = (int)p.V[4]; }
        return strength;
    }

    void RestoreOthers() {
        foreach (WF.Screen s in WF.Screen.AllScreens) {
            string d = s.DeviceName; Orig o;
            if (d == home || !orig.TryGetValue(Panel_.Id(d), out o)) continue;
            Ramp.Set(d, o.Ramp);
            Panel_.Write(d, o.Panel);
            if (o.Vib >= 0) Nv.SetVib(d, o.Vib);
            if (o.Hue >= 0) Nv.SetHue(d, o.Hue);
        }
    }

    static Orig Capture(string d) {
        Orig o = new Orig(); o.Ramp = Ramp.Get(d); o.Vib = Nv.GetVib(d); o.Hue = Nv.GetHue(d); o.Panel = Panel_.Read(d);
        return o.Ramp == null ? null : o;
    }

    // Works out which monitor Normal belongs to. When that changes, the old monitor is left on its
    // normal colors and Normal takes over the new monitor's own.
    void SetHome(bool cleanStart) {
        string main = WF.Screen.PrimaryScreen.DeviceName, dev = main;
        foreach (WF.Screen s in WF.Screen.AllScreens) if (Panel_.Id(s.DeviceName) == target) dev = s.DeviceName;
        string id = Panel_.Id(dev);
        if (normalFor == "") normalFor = id;
        Preset n = presets[0];
        if (normalFor != id && orig.ContainsKey(id)) {
            WF.Screen old = WF.Screen.AllScreens.FirstOrDefault(s => Panel_.Id(s.DeviceName) == normalFor);
            if (old != null && !cleanStart) {
                PutOn(old.DeviceName, n);
                Orig c = Capture(old.DeviceName); if (c != null) orig[normalFor] = c;
            } else if (old == null) {   // unplugged: remember its colors for when it comes back
                Orig c = new Orig(); c.Panel = Panel_.FromPreset(n.V); c.Ramp = Ramp.Build(c.Panel, 1); c.Vib = nv ? (int)n.V[3] : -1; c.Hue = nv ? (int)n.V[4] : -1;
                orig[normalFor] = c;
            }
            if (n.First != null) firsts[normalFor] = n.First;
            Orig o = orig[id];
            n.V = Panel_.ToPreset(o.Panel, o.Vib, o.Hue);
            if (!firsts.TryGetValue(id, out n.First)) n.First = (double[])n.V.Clone();
            lastRaw = o.Panel; lastVib = o.Vib; lastHue = o.Hue;
            normalFor = id; WriteBackup(); Dirty();
            if (active == n) ShowActive();
        }
        home = dev;
    }

    void FillMonitors() {
        loading = true;
        monList.Items.Clear();
        WF.Screen[] all = WF.Screen.AllScreens.OrderBy(s => s.Primary ? 0 : 1).ToArray();
        List<string> used = new List<string>();
        foreach (WF.Screen s in all) {
            string n = Panel_.Name(s.DeviceName), label = n; int i = 2;
            while (used.Contains(label)) label = n + " (" + i++ + ")";
            used.Add(label);
            AddMonitor(label + (s.Primary ? " (main)" : ""), s.Primary ? "primary" : Panel_.Id(s.DeviceName), target != "all" && s.DeviceName == home);
        }
        if (all.Length > 1 || target == "all") AddMonitor("All monitors", "all", target == "all");
        loading = false;
    }
    void AddMonitor(string label, string tag, bool selected) {
        ComboBoxItem c = new ComboBoxItem(); c.Content = label; c.Tag = tag;
        monList.Items.Add(c);
        if (selected) monList.SelectedItem = c;
    }

    // Normal starts out as whatever this computer's control panel is set to. Later starts pick up
    // panel changes made while the app was closed, but not after a crash, when the panel may hold another preset.
    void ImportNormal(Preset n, bool crashed) {
        Orig o;
        if (!orig.TryGetValue(Panel_.Id(home), out o)) { if (n.First == null) n.First = (double[])n.V.Clone(); return; }
        double[] v = Panel_.ToPreset(o.Panel, o.Vib, o.Hue);
        if (n.First == null) { n.First = v; n.V = (double[])v.Clone(); Dirty(); }
        else if (!crashed && !v.SequenceEqual(n.V)) { n.V = v; Dirty(); }
    }

    void SaveOriginals() {
        if (orig.Count == 0 && File.Exists(Backup)) {
            try {
                foreach (string line in File.ReadAllLines(Backup)) {
                    string[] f = line.Split('|'); Orig o = new Orig();
                    o.Vib = int.Parse(f[1]); o.Ramp = Array.ConvertAll(f[2].Split(','), ushort.Parse); o.Hue = f.Length > 3 ? int.Parse(f[3]) : -1;
                    o.Panel = f.Length > 4 ? (f[4] == "" ? null : Array.ConvertAll(f[4].Split(','), int.Parse)) : Panel_.Read(f[0]);
                    if (o.Ramp.Length == 768) orig[f[0].StartsWith(@"\\.\") ? Panel_.Id(f[0]) : f[0]] = o;
                }
            } catch { orig.Clear(); }
        }
        foreach (WF.Screen s in WF.Screen.AllScreens) {
            string id = Panel_.Id(s.DeviceName);
            if (orig.ContainsKey(id)) continue;
            Orig o = Capture(s.DeviceName); if (o != null) orig[id] = o;
        }
        WriteBackup();
    }

    // If you changed the control panel while Normal was on, Normal takes those colors.
    void FollowPanel() {
        if (active == null || !active.Original) return;
        foreach (WF.Screen s in WF.Screen.AllScreens) {
            string d = s.DeviceName; Orig o; if (!orig.TryGetValue(Panel_.Id(d), out o)) continue;
            int[] p = Panel_.Read(d); int vib = Nv.GetVib(d), hue = Nv.GetHue(d);
            if (d == home) {
                bool moved = p != null && (lastRaw == null || !p.SequenceEqual(lastRaw));
                if (moved) { o.Panel = p; double[] v = Panel_.ToPreset(p, -1, -1); for (int i = 0; i < 3; i++) active.V[i] = v[i]; }
                if (vib >= 0 && vib != lastVib) { active.V[3] = Preset.Clamp(3, vib); moved = true; }
                if (hue >= 0 && hue != lastHue) { active.V[4] = Preset.Clamp(4, hue); moved = true; }
                if (moved) Dirty();
                continue;
            }
            bool same = p == null ? o.Panel == null : o.Panel != null && p.SequenceEqual(o.Panel);
            if (same && vib == o.Vib && hue == o.Hue) continue;
            if (!same) { ushort[] r = Ramp.Get(d); if (r != null) o.Ramp = r; o.Panel = p; }
            o.Vib = vib; o.Hue = hue;
        }
        WriteBackup();
    }

    void WriteBackup() {
        try { File.WriteAllLines(Backup, orig.Select(o => o.Key + "|" + o.Value.Vib + "|" + string.Join(",", o.Value.Ramp) + "|" + o.Value.Hue + "|" + (o.Value.Panel == null ? "" : string.Join(",", o.Value.Panel))).ToArray()); } catch { }
    }

    // ---- keys ----
    void UnregisterKeys() { for (int i = 0; i < registered; i++) UnregisterHotKey(hwnd, i); registered = 0; mouseTimer.Stop(); }

    void RegisterKeys() {
        UnregisterKeys();
        List<string> bad = new List<string>();
        for (int i = 0; i < presets.Count; i++) {
            uint m, vk;
            if (presets[i].Hotkey == "") continue;
            if (!Keys.Parse(presets[i].Hotkey, out m, out vk)) bad.Add(presets[i].KeyText);
            else if (Keys.IsMouse(vk)) mouseTimer.Start();
            else if (!RegisterHotKey(hwnd, i, m | 0x4000, vk)) bad.Add(presets[i].KeyText);
        }
        registered = presets.Count;
        if (bad.Count > 0) Say("Another app or Windows is already using " + string.Join(", ", bad.ToArray()) + ". Choose a different key for that preset.");
        BuildTrayMenu();
    }

    void BuildTrayMenu() {
        WF.ContextMenuStrip menu = new WF.ContextMenuStrip();
        menu.Items.Add("Open", null, delegate { ShowWindow(); });
        menu.Items.Add("Exit (back to normal colors)", null, delegate { Quit(); });
        tray.ContextMenuStrip = menu;
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) {
        if (msg == 0x0312 && w.ToInt32() < presets.Count) { handled = true; Activate(presets[w.ToInt32()]); }
        return IntPtr.Zero;
    }

    static uint HeldMods() {
        return (uint)((GetAsyncKeyState(0x12) < 0 ? 1 : 0) | (GetAsyncKeyState(0x11) < 0 ? 2 : 0) | (GetAsyncKeyState(0x10) < 0 ? 4 : 0));
    }

    void PollMouse() {
        for (int vk = 4; vk <= 6; vk++) {
            bool d = GetAsyncKeyState(vk) < 0;
            if (d && !mouseDown[vk]) {
                string key = Keys.Format(HeldMods(), (uint)vk);
                Preset p = presets.FirstOrDefault(x => x.Hotkey == key);
                if (p != null) { mouseDown[vk] = true; Activate(p); continue; }
            }
            mouseDown[vk] = d;
        }
    }

    void StartCapture() {
        capturing = true; UnregisterKeys();
        keyBtn.Content = "Press a key...";
        Say("Press any key, a combination like Ctrl + F6, or a mouse side button. Esc cancels.");
    }

    void EndCapture(string key) {
        capturing = false;
        string msg = "No change made to the key.";
        if (key != null) {
            Preset other = presets.FirstOrDefault(x => x != active && x.Hotkey != "" && x.KeyText == Keys.Pretty(key));
            uint m, vk; Keys.Parse(key, out m, out vk);
            if (other != null) msg = Keys.Pretty(key) + " already belongs to " + other.Name + ". Choose a different key.";
            else if (!Keys.IsMouse(vk) && !RegisterHotKey(hwnd, 9999, m | 0x4000, vk)) msg = Keys.Pretty(key) + " is already used by another app or Windows. Choose a different key.";
            else {
                UnregisterHotKey(hwnd, 9999);
                active.Hotkey = key; Dirty();
                msg = "Key set to " + Keys.Pretty(key) + ".";
                bool safe = (m & ~4u) != 0 || (vk >= 0x70 && vk <= 0x87) || Keys.IsMouse(vk);
                if (!safe) msg += " While this app runs, that key only switches presets and won't work in games or typing.";
            }
        }
        ShowActive(); RegisterKeys(); Say(msg);
    }

    void CaptureKey(object s, KeyEventArgs e) {
        if (!capturing) return;
        e.Handled = true;
        Key k = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key == Key.DeadCharProcessed ? e.DeadCharProcessedKey : e.Key;
        if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LeftShift || k == Key.RightShift || k == Key.LWin || k == Key.RWin) return;
        if (k == Key.Escape) { EndCapture(null); return; }
        int vk = KeyInterop.VirtualKeyFromKey(k);
        if (vk == 0) return;
        ModifierKeys mk = Keyboard.Modifiers;
        uint m = (uint)(((mk & ModifierKeys.Alt) != 0 ? 1 : 0) | ((mk & ModifierKeys.Control) != 0 ? 2 : 0) | ((mk & ModifierKeys.Shift) != 0 ? 4 : 0));
        EndCapture(Keys.Format(m, (uint)vk));
    }

    void CaptureMouse(object s, MouseButtonEventArgs e) {
        if (!capturing) return;
        e.Handled = true;
        uint vk = e.ChangedButton == MouseButton.Middle ? 4u : e.ChangedButton == MouseButton.XButton1 ? 5u : e.ChangedButton == MouseButton.XButton2 ? 6u : 0;
        if (vk != 0) mouseDown[vk] = true;   // this press sets the key, it shouldn't also trigger it
        EndCapture(vk == 0 ? null : Keys.Format(HeldMods(), vk));
    }

    // ---- file ----
    void Load() {
        Preset p = null; int savedBy = 0;
        try {
            foreach (string raw in File.Exists(Ini) ? File.ReadAllLines(Ini) : new string[0]) {
                string l = raw.Trim();
                if (l == "" || l[0] == ';') continue;
                if (l[0] == '[') {
                    string n = l.Substring(1).TrimEnd(']'); p = null;
                    if (n.ToLowerInvariant() != "settings") { p = new Preset(); p.Name = n; presets.Add(p); }
                    continue;
                }
                int eq = l.IndexOf('='); if (eq < 0) continue;
                string k = l.Substring(0, eq).Trim().ToLowerInvariant(), v = l.Substring(eq + 1).Trim(); double d;
                if (p == null) { if (k == "monitor") target = v; if (k == "normalfor") normalFor = v;
                    if (k == "othernormal") { string[] q = v.Split('|'); firsts[q[0]] = q[1].Split(' ').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray(); }
                    if (k == "traytip") trayTipShown = v == "shown"; if (k == "version") int.TryParse(v, out savedBy); }
                else if (k == "name") p.Name = v;
                else if (k == "original") p.Original = v.ToLowerInvariant() == "yes";
                else if (k == "hotkey") { uint m, vk; p.Hotkey = Keys.Parse(v, out m, out vk) ? Keys.Format(m, vk) : ""; }
                else if (k == "first") {
                    double[] f = v.Split(' ').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                    if (f.Length == 5) p.First = f.Select((x, i) => Preset.Clamp(i, x)).ToArray();
                }
                else {
                    int i = Array.FindIndex(Preset.IniNames, x => x.ToLowerInvariant() == k);
                    if (i >= 0 && double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && !double.IsNaN(d)) p.V[i] = Preset.Clamp(i, d);
                }
            }
        } catch (Exception e) { MessageBox.Show("Couldn't read presets.ini: " + e.Message, "Color Presets"); }
        bool firstOpen = presets.Count == 0;
        Preset normal = presets.FirstOrDefault(x => x.Original);
        if (normal == null) { normal = new Preset(); normal.Name = "Normal"; normal.Original = true; normal.Hotkey = "Ctrl+Alt+D1"; presets.Insert(0, normal); }
        else presets.Move(presets.IndexOf(normal), 0);
        double[] dark = { 50, 60, 2.8, 60, 0 };   // brightness, contrast, gamma, vibrance, hue
        if (firstOpen) { Preset d = new Preset(); d.Name = "See in dark"; d.Hotkey = "Ctrl+Alt+D2"; d.V = dark; presets.Add(d); Dirty(); }
        // Early versions came with three more presets. Drop them once; later presets with these names are the user's own.
        if (savedBy < 6) {
            foreach (Preset x in presets.Where(x => !x.Original && (x.Name == "Vivid" || x.Name == "Competitive" || x.Name == "Night")).ToList()) presets.Remove(x);
            Dirty();
        }
        // Earlier versions shipped a milder one. Update it only if it was never changed.
        Preset old = presets.FirstOrDefault(x => x.Name == "See in dark" && x.V.SequenceEqual(new double[] { 55, 50, 1.4, 60, 0 }));
        if (old != null) { old.V = dark; Dirty(); }
    }

    void Save() {
        saveTimer.Stop();
        StringBuilder b = new StringBuilder("; Saved by Color Presets. Edit presets in the app.\r\n[Settings]\r\nVersion=7\r\n");
        b.AppendLine("Monitor=" + target).AppendLine("NormalFor=" + normalFor);
        foreach (KeyValuePair<string, double[]> f in firsts) if (f.Key != normalFor) b.AppendLine("OtherNormal=" + f.Key + "|" + string.Join(" ", f.Value.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray()));
        if (trayTipShown) b.AppendLine("TrayTip=shown");
        for (int n = 0; n < presets.Count; n++) {
            Preset p = presets[n];
            b.AppendLine().AppendLine("[Preset " + (n + 1) + "]").AppendLine("Name=" + p.Name).AppendLine("Hotkey=" + p.Hotkey);
            if (p.Original) b.AppendLine("Original=yes").AppendLine("First=" + string.Join(" ", p.First.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray()));
            for (int i = 0; i < 5; i++) b.AppendLine(Preset.IniNames[i] + "=" + Show(i, p.V[i]));
        }
        try {
            File.WriteAllText(Ini + ".tmp", b.ToString());
            if (File.Exists(Ini)) File.Replace(Ini + ".tmp", Ini, null); else File.Move(Ini + ".tmp", Ini);
        } catch (Exception e) { Say("Couldn't save your presets: " + e.Message); }
    }

    void Quit() {
        if (quitting) return;
        quitting = true; Keyboard.ClearFocus(); UnregisterKeys(); FollowPanel(); active = presets[0]; Apply(); Save();
        try { File.Delete(Backup); } catch { }
        tray.Visible = false; Application.Current.Shutdown();
    }

    [STAThread]
    static void Main(string[] args) {
        if (args.Length > 1 && args[0] == "--status") {   // writes current display state, for troubleshooting
            Nv.Init();
            File.WriteAllLines(args[1], WF.Screen.AllScreens.Select(s => { ushort[] r = Ramp.Get(s.DeviceName);
                return s.DeviceName + " vib=" + Nv.GetVib(s.DeviceName) + " hue=" + Nv.GetHue(s.DeviceName) + " panel=" + string.Join(",", Panel_.Read(s.DeviceName) ?? new int[0]) + " ramp=" + (r == null ? "?" : r[32] + "," + r[128] + "," + r[224]); }).ToArray());
            return;
        }
        int da = Array.IndexOf(args, "--data");
        if (da >= 0 && da + 1 < args.Length) DataDir = Path.GetFullPath(args[da + 1]);
        try { Directory.CreateDirectory(DataDir); } catch (Exception e) { MessageBox.Show("Can't create the settings folder: " + e.Message, "Color Presets"); return; }
        string hash = DataDir.TrimEnd('\\').ToLowerInvariant().GetHashCode().ToString("x"), id = "ColorPresetsApp7_" + hash;
        bool first, x;
        EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_Show", out first);
        EventWaitHandle quit = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_Quit", out x);
        if (args.Contains("--exit")) { if (!first) quit.Set(); return; }
        if (!first) { show.Set(); return; }
        if (!args.Contains("--keep-old")) { CloseOldVersion("ColorPresets_Quit"); string old = Dir.ToLowerInvariant().GetHashCode().ToString("x") + "_Quit";
            CloseOldVersion("ColorPresetsApp_" + old); CloseOldVersion("ColorPresetsApp3_" + old); for (int v = 4; v < 7; v++) CloseOldVersion("ColorPresetsApp" + v + "_" + hash + "_Quit"); }
        Application app = new Application(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        new Main_(show, quit, args.Contains("--tray"));   // --tray: start without opening the window
        app.Run();
        GC.KeepAlive(show); GC.KeepAlive(quit);
    }

    // Older versions would fight over the same keys. Ask one to restore colors and exit.
    static void CloseOldVersion(string name) {
        for (int i = 0; i < 50; i++) {
            try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(name)) if (i == 0) e.Set(); }
            catch (WaitHandleCannotBeOpenedException) { return; }
            catch { return; }
            Thread.Sleep(100);
        }
    }
}
