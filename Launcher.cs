using System.ComponentModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Poki.LauncherChecks")]

namespace Poki;

internal static class PrimaryViews
{
    public static readonly string[] Names = { "Shortcuts", "Chat", "Reminders", "Email", "Usage", "Settings" };
    public static int PageIndex(string view) => view switch
    {
        "Chat" => 0, "Reminders" => 1, "Email" => 2, "Usage" => 3, "Settings" => 4, _ => 5
    };
    public static Point PopupLocation(Rectangle anchor, Size popup, Rectangle workArea)
    {
        var x = anchor.Left + (anchor.Width - popup.Width) / 2;
        return new Point(Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - popup.Width)),
            Math.Clamp(anchor.Top - popup.Height - 6, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - popup.Height)));
    }
}

internal static class BrandAssets
{
    private static readonly Lazy<Bitmap> robot = new(() =>
    {
        using var stream = typeof(BrandAssets).Assembly.GetManifestResourceStream("Poki.Assets.robot-head.png")
            ?? throw new InvalidOperationException("The POKI robot asset is missing.");
        using var loaded = new Bitmap(stream);
        return new Bitmap(loaded);
    });
    public static Bitmap Robot => robot.Value;
    private static readonly Lazy<Bitmap> catMark = new(() =>
    {
        using var stream = typeof(BrandAssets).Assembly.GetManifestResourceStream("Poki.Assets.cat-mark.png")
            ?? throw new InvalidOperationException("The POKI cat mark is missing.");
        using var loaded = new Bitmap(stream);
        return new Bitmap(loaded);
    });
    public static Bitmap CatMark => catMark.Value;
    // Keep the asset's original tilt and proportions, even if Windows resizes a window.
    public static Rectangle FitRobot(Size bounds)
    {
        var scale = Math.Min((double)bounds.Width / Robot.Width, (double)bounds.Height / Robot.Height);
        var width = Math.Max(1, (int)Math.Round(Robot.Width * scale));
        var height = Math.Max(1, (int)Math.Round(Robot.Height * scale));
        return new Rectangle((bounds.Width - width) / 2, (bounds.Height - height) / 2, width, height);
    }
    public static Icon CreateIcon()
    {
        using var stream = typeof(BrandAssets).Assembly.GetManifestResourceStream("Poki.Assets.poki.ico")
            ?? throw new InvalidOperationException("The POKI app icon is missing.");
        using var icon = new Icon(stream, 64, 64);
        return (Icon)icon.Clone();
    }
}

internal sealed class BrandWordmark : Control
{
    public BrandWordmark()
    {
        DoubleBuffered = true; ForeColor = Color.White;
        Font = UiTheme.TextFont(22, true);
        AccessibleName = "POKI"; AccessibleRole = AccessibleRole.Graphic;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var size = Math.Max(1, Math.Min(Height - 8, 58));
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        e.Graphics.DrawImage(BrandAssets.CatMark, new Rectangle(0, (Height - size) / 2, size, size));
        TextRenderer.DrawText(e.Graphics, "poki", Font, new Rectangle(size + 4, 0, Math.Max(0, Width - size - 4), Height), ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

internal static class ShortcutService
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<Bitmap>>> iconCache = new(StringComparer.OrdinalIgnoreCase);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW", ExactSpelling = true)]
    private static extern uint ExtractIconEx(string path, int index, IntPtr[] large, IntPtr[] small, uint count);
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, uint flags, out IntPtr bitmap);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItemImageFactory factory);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, Bits;
        public uint Compression, ImageSize; public int XPixels, YPixels; public uint ColorsUsed, ColorsImportant;
    }
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] pixels, ref BitmapInfo info, uint usage);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();

    public static string ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose an application or Windows shortcut.");
        var fullPath = Path.GetFullPath(path);
        var extension = Path.GetExtension(fullPath);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an .exe application or a Windows .lnk shortcut.");
        if (!File.Exists(fullPath)) throw new FileNotFoundException("This application was moved or removed. Update its shortcut in Settings.");
        return fullPath;
    }
    public static void Open(AppShortcut shortcut)
    {
        var path = ValidatePath(shortcut.Path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
    // Shell icon discovery can touch disk or resolve a shortcut. Cache one source bitmap per path,
    // then give each tile its own clone so rebuilding the launcher never flashes a fallback icon.
    private static Task<Bitmap> CachedIconAsync(string path) => iconCache.GetOrAdd(path,
        key => new Lazy<Task<Bitmap>>(() => LoadIconCoreAsync(key), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    public static async Task<Bitmap> LoadIconAsync(string path) => new(await CachedIconAsync(path).ConfigureAwait(false));
    public static void Prewarm(IEnumerable<AppShortcut> shortcuts)
    {
        foreach (var shortcut in shortcuts) _ = CachedIconAsync(shortcut.Path);
    }
    public static async Task PreloadAsync(IEnumerable<AppShortcut> shortcuts)
    {
        // Do not cache a generic fallback when Windows shell lookup is slow. The tiles
        // keep awaiting the same real lookup and repaint with the resolved icon later.
        var preload = Task.WhenAll(shortcuts.Select(shortcut => CachedIconAsync(shortcut.Path)));
        await Task.WhenAny(preload, Task.Delay(2000)).ConfigureAwait(false);
    }
    private static Task<Bitmap> LoadIconCoreAsync(string path) => Task.Run(() =>
    {
        var comResult = CoInitializeEx(IntPtr.Zero, 0);
        try
        {
            if (File.Exists(path))
            {
                if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var source in ShortcutIconSources(path))
                    {
                        var resolved = TryExtractIcon(source.Path, source.Index) ?? TryShellImage(source.Path);
                        if (resolved != null) return resolved;
                    }
                }
                return TryExtractIcon(path, 0) ?? TryShellImage(path) ?? TryFileIcon(path) ?? SystemIcons.Application.ToBitmap();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or ExternalException) { }
        finally
        {
            if (comResult >= 0) CoUninitialize();
        }
        return SystemIcons.Application.ToBitmap();
    });

    private static List<(string Path, int Index)> ShortcutIconSources(string path)
    {
        var result = new List<(string Path, int Index)>();
        object? shell = null, folder = null, item = null, scripting = null, link = null;
        try
        {
            // Store shortcuts have a Shell target/AppUserModelID, often no executable path.
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type != null)
            {
                shell = Activator.CreateInstance(type);
                folder = ((dynamic)shell!).NameSpace(Path.GetDirectoryName(path)!);
                if (folder != null) item = ((dynamic)folder).ParseName(Path.GetFileName(path));
                if (item != null)
                {
                    string target = Convert.ToString(((dynamic)item).ExtendedProperty("System.Link.TargetParsingPath")) ?? "";
                    string appId = Convert.ToString(((dynamic)item).ExtendedProperty("System.AppUserModel.ID")) ?? "";
                    if (target.Length > 0) result.Add((Path.IsPathRooted(target) || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                        ? target : "shell:AppsFolder\\" + target, 0));
                    if (appId.Length > 0) result.Add(("shell:AppsFolder\\" + appId, 0));
                }
            }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidCastException) { }
        finally
        {
            ReleaseCom(item); ReleaseCom(folder); ReleaseCom(shell);
        }
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return result;
            scripting = Activator.CreateInstance(type);
            link = ((dynamic)scripting!).CreateShortcut(path);
            string location = Convert.ToString(((dynamic)link).IconLocation) ?? "";
            var comma = location.LastIndexOf(','); var index = 0;
            if (comma >= 0 && int.TryParse(location[(comma + 1)..].Trim(), out var parsed)) { index = parsed; location = location[..comma]; }
            location = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
            if (File.Exists(location)) result.Insert(0, (location, index));
            string target = Environment.ExpandEnvironmentVariables(Convert.ToString(((dynamic)link).TargetPath) ?? "");
            if (File.Exists(target) && !result.Any(source => source.Path.Equals(target, StringComparison.OrdinalIgnoreCase))) result.Add((target, 0));
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or IOException or InvalidCastException) { }
        finally { ReleaseCom(link); ReleaseCom(scripting); }
        return result;
    }
    private static void ReleaseCom(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }
    private static Bitmap? TryExtractIcon(string path, int index)
    {
        if (!File.Exists(path) || Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        var large = new IntPtr[1]; var small = new IntPtr[1];
        try
        {
            ExtractIconEx(path, index, large, small, 1);
            var handle = large[0] != IntPtr.Zero ? large[0] : small[0];
            if (handle == IntPtr.Zero) return null;
            using var icon = Icon.FromHandle(handle); return icon.ToBitmap();
        }
        finally
        {
            if (large[0] != IntPtr.Zero) DestroyIcon(large[0]);
            if (small[0] != IntPtr.Zero) DestroyIcon(small[0]);
        }
    }
    private static Bitmap? TryShellImage(string path)
    {
        IShellItemImageFactory? factory = null; var handle = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) < 0 || factory == null) return null;
            // ICONONLY | BIGGERSIZEOK: extract the actual app icon, off the UI thread.
            if (factory.GetImage(new Size(64, 64), 0x5, out handle) < 0 || handle == IntPtr.Zero) return null;
            return CopyShellBitmap(handle);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or ExternalException) { return null; }
        finally { if (handle != IntPtr.Zero) DeleteObject(handle); ReleaseCom(factory); }
    }
    private static Bitmap? CopyShellBitmap(IntPtr handle)
    {
        // FromHbitmap discards the Shell bitmap's alpha channel, causing black squares.
        var dc = GetDC(IntPtr.Zero);
        try
        {
            var info = new BitmapInfo { Size = (uint)Marshal.SizeOf<BitmapInfo>() };
            if (GetDIBits(dc, handle, 0, 0, Array.Empty<byte>(), ref info, 0) == 0) return null;
            var width = info.Width; var height = Math.Abs(info.Height);
            if (width <= 0 || height <= 0 || width > 1024 || height > 1024) return null;
            info = new BitmapInfo { Size = (uint)Marshal.SizeOf<BitmapInfo>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
            var pixels = new byte[width * height * 4];
            if (GetDIBits(dc, handle, 0, (uint)height, pixels, ref info, 0) != height) return null;
            var hasAlpha = false;
            for (var i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { hasAlpha = true; break; }
            if (!hasAlpha) for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                for (var row = 0; row < height; row++)
                    Marshal.Copy(pixels, row * width * 4, IntPtr.Add(data.Scan0, row * data.Stride), width * 4);
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }
        finally { if (dc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, dc); }
    }
    private static Bitmap? TryFileIcon(string path)
    {
        var handle = IntPtr.Zero;
        try
        {
            if (SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x100) == IntPtr.Zero) return null;
            handle = info.Icon;
            if (handle == IntPtr.Zero) return null;
            using var icon = Icon.FromHandle(handle); return icon.ToBitmap();
        }
        finally { if (handle != IntPtr.Zero) DestroyIcon(handle); }
    }
}

internal sealed class ShortcutTile : Button
{
    private readonly string targetPath;
    private Bitmap? appIcon;
    private bool loading;
    private bool hovered;
    public ShortcutTile(AppShortcut shortcut)
    {
        targetPath = shortcut.Path;
        AccessibleName = shortcut.Name;
        AccessibleDescription = "Open " + shortcut.Name;
        Size = new Size(64, 64); Margin = new Padding(6);
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        BackColor = UiTheme.Field; Cursor = Cursors.Hand;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
    }
    protected override async void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (loading || appIcon != null) return;
        loading = true;
        try
        {
            var bitmap = await ShortcutService.LoadIconAsync(targetPath);
            if (IsDisposed) bitmap.Dispose();
            else { appIcon = bitmap; Invalidate(); }
        }
        catch { /* Keep the local fallback glyph if Windows cannot resolve an icon. */ }
        finally { loading = false; }
    }
    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var outline = new GraphicsPath();
        const int d = 20;
        outline.AddArc(1, 1, d, d, 180, 90); outline.AddArc(Width - d - 2, 1, d, d, 270, 90);
        outline.AddArc(Width - d - 2, Height - d - 2, d, d, 0, 90); outline.AddArc(1, Height - d - 2, d, d, 90, 90); outline.CloseFigure();
        using var fill = new SolidBrush(hovered || Focused ? UiTheme.Hover : BackColor);
        e.Graphics.FillPath(fill, outline);
        if (Focused) { using var border = new Pen(UiTheme.Accent, 2); e.Graphics.DrawPath(border, outline); }
        if (appIcon != null)
        {
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var side = Math.Min(40, Math.Min(Width, Height) - 20);
            e.Graphics.DrawImage(appIcon, new Rectangle((Width - side) / 2, (Height - side) / 2, side, side));
        }
        else TextRenderer.DrawText(e.Graphics, "▦", Font, ClientRectangle, UiTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) appIcon?.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class ShortcutGrid : UserControl
{
    private readonly FlowLayoutPanel icons = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(2) };
    private readonly Label empty = new() { Dock = DockStyle.Fill, Text = "Your apps, one click away.\n\nAdd an app in Settings to see its icon here.", ForeColor = UiTheme.Muted, TextAlign = ContentAlignment.MiddleCenter };
    private readonly ToolTip tips = new() { InitialDelay = 350, AutoPopDelay = 5000 };
    public event Action<AppShortcut>? ShortcutClicked;
    public ShortcutGrid()
    {
        BackColor = UiTheme.Canvas; icons.BackColor = BackColor;
        Controls.Add(icons); Controls.Add(empty);
    }
    public void SetShortcuts(IEnumerable<AppShortcut> shortcuts)
    {
        icons.SuspendLayout(); tips.RemoveAll();
        while (icons.Controls.Count > 0) { var item = icons.Controls[0]; icons.Controls.RemoveAt(0); item.Dispose(); }
        foreach (var shortcut in shortcuts)
        {
            var tile = new ShortcutTile(shortcut);
            tips.SetToolTip(tile, shortcut.Name);
            tile.Click += (_, _) => ShortcutClicked?.Invoke(shortcut);
            icons.Controls.Add(tile);
        }
        empty.Visible = icons.Controls.Count == 0; icons.Visible = !empty.Visible;
        icons.ResumeLayout();
    }
    protected override void Dispose(bool disposing) { if (disposing) tips.Dispose(); base.Dispose(disposing); }
}

internal sealed class LauncherActionButton : Button
{
    private readonly bool menu;
    private bool hovered;
    public LauncherActionButton(bool menu)
    {
        this.menu = menu;
        Size = new Size(42, 42); Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }
    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.Canvas);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (hovered || (Focused && ShowFocusCues))
        {
            using var background = new SolidBrush(UiTheme.Hover);
            e.Graphics.FillEllipse(background, 2, 2, Width - 4, Height - 4);
        }
        using var pen = new Pen(UiTheme.Text, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var x = (Width - 18) / 2f; var y = (Height - 18) / 2f;
        if (menu)
        {
            for (var line = 0; line < 3; line++) e.Graphics.DrawLine(pen, x, y + line * 9, x + 18, y + line * 9);
        }
        else
        {
            e.Graphics.DrawLine(pen, x, y, x + 18, y + 18);
            e.Graphics.DrawLine(pen, x + 18, y, x, y + 18);
        }
    }
}

internal sealed class ShortcutLauncherForm : Form
{
    private readonly PokiApp app;
    private readonly ShortcutGrid grid = new() { Dock = DockStyle.Fill };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 48, Visible = false, ForeColor = UiTheme.Accent, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolTip tips = new();
    public ShortcutLauncherForm(PokiApp app)
    {
        this.app = app;
        Text = "POKI · Shortcuts"; Icon = BrandAssets.CreateIcon();
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = UiTheme.Canvas; ForeColor = Color.White; Font = UiTheme.TextFont(10);
        ApplyOpacity();
        Padding = new Padding(18); KeyPreview = true; DoubleBuffered = true;
        var header = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = UiTheme.Canvas };
        header.Controls.Add(new BrandWordmark { Dock = DockStyle.Left, Width = 145, Height = 54 });
        header.Controls.Add(new Label { Text = "YOUR ISLAND", Dock = DockStyle.Bottom, Height = 20, ForeColor = UiTheme.Muted, Font = UiTheme.TextFont(8, true), Padding = new Padding(4, 0, 0, 0) });
        var actions = new Panel { Dock = DockStyle.Right, Width = 96 };
        var expand = ActionButton(true, "Open full POKI workspace", (_, _) => { Hide(); app.Open(5); });
        var close = ActionButton(false, "Close shortcuts", (_, _) => Hide());
        expand.Location = new Point(0, 15); close.Location = new Point(52, 15);
        actions.Controls.Add(expand); actions.Controls.Add(close); header.Controls.Add(actions);
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(0, 4, 0, 0), BackColor = UiTheme.Canvas };
        var quit = new PokiButton
        {
            Text = "Quit Poki", AccessibleName = "Quit Poki",
            AccessibleDescription = "Stop Poki completely, including the desktop cat.",
            Dock = DockStyle.Right, Width = 96, Font = UiTheme.TextFont(8.5f),
            BackColor = UiTheme.Sidebar, ForeColor = UiTheme.Muted,
            FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TabStop = true
        };
        quit.FlatAppearance.BorderSize = 0;
        quit.FlatAppearance.MouseOverBackColor = UiTheme.Hover;
        tips.SetToolTip(quit, "Quit Poki and stop the desktop cat");
        quit.Click += (_, _) => app.Exit();
        footer.Controls.Add(quit);
        grid.ShortcutClicked += shortcut =>
        {
            try { ShortcutService.Open(shortcut); Hide(); }
            catch (Exception ex)
            {
                status.Text = ex.Message;
                if (!status.Visible)
                {
                    var area = Screen.FromRectangle(Bounds).WorkingArea;
                    Height = Math.Min(Height + 48, area.Height);
                    Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
                }
                status.Visible = true; tips.SetToolTip(status, ex.Message);
            }
        };
        Controls.Add(grid); Controls.Add(status); Controls.Add(footer); Controls.Add(header);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { e.Handled = true; Hide(); } };
        Deactivate += (_, _) => Hide();
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
    }
    private Button ActionButton(bool menu, string name, EventHandler action)
    {
        var button = new LauncherActionButton(menu) { AccessibleName = name };
        tips.SetToolTip(button, name); button.Click += action; return button;
    }
    public async void ShowNear(Rectangle anchor)
    {
        await ShortcutService.PreloadAsync(app.Data.AppShortcuts);
        if (IsDisposed) return;
        RefreshShortcuts();
        var area = Screen.FromRectangle(anchor).WorkingArea;
        var rows = Math.Max(1, (app.Data.AppShortcuts.Count + 3) / 4);
        Size = new Size(Math.Min(390, area.Width), Math.Min(Math.Min(552, 158 + rows * 84), area.Height));
        Location = PrimaryViews.PopupLocation(anchor, Size, area);
        TopMost = app.Data.TopMost; Show(); Activate();
    }
    internal void ApplyOpacity() => Opacity = Math.Clamp(app.Data.WindowOpacity, 55, 100) / 100.0;
    public void RefreshShortcuts()
    {
        grid.SetShortcuts(app.Data.AppShortcuts);
        status.Text = ""; status.Visible = false;
    }
    private GraphicsPath RoundedOutline()
    {
        var path = new GraphicsPath();
        var d = Math.Min(40, Math.Min(Width - 2, Height - 2));
        path.AddArc(0, 0, d, d, 180, 90); path.AddArc(Width - d - 1, 0, d, d, 270, 90);
        path.AddArc(Width - d - 1, Height - d - 1, d, d, 0, 90); path.AddArc(0, Height - d - 1, d, d, 90, 90);
        path.CloseFigure(); return path;
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width < 3 || Height < 3) return;
        using var outline = RoundedOutline();
        var oldRegion = Region; Region = new Region(outline); oldRegion?.Dispose();
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var border = new Pen(UiTheme.Border);
        using var outline = RoundedOutline(); e.Graphics.DrawPath(border, outline);
    }
    protected override void Dispose(bool disposing) { if (disposing) tips.Dispose(); base.Dispose(disposing); }
}

internal sealed class LayeredRobot : IDisposable
{
    private readonly Dictionary<int, IntPtr> frames = new();
    private Bitmap? scaledRobot;
    private Size canvasSize;
    private IntPtr memory;
    private IntPtr originalBitmap;
    private int displayedFrame = int.MinValue;
    public static float FloatOffset(double phase) => (float)(Math.Sin(phase) * 3);
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Blend { public byte Operation, Flags, Alpha, Format; }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr dc, ref Point destination, ref Size size,
        IntPtr sourceDC, ref Point source, int key, ref Blend blend, int flags);
    public void Render(Form window, float offset = 0)
    {
        if (canvasSize != window.Size || scaledRobot == null)
        {
            Dispose(); canvasSize = window.Size;
            scaledRobot = new Bitmap(Math.Max(1, window.Width - 8), Math.Max(1, window.Height - 8), PixelFormat.Format32bppPArgb);
            using var graphics = Graphics.FromImage(scaledRobot);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(BrandAssets.Robot, BrandAssets.FitRobot(scaledRobot.Size));
            memory = CreateCompatibleDC(IntPtr.Zero);
        }
        // 1/8-pixel frames retain smooth motion without rebuilding or moving the HWND every tick.
        var frame = (int)Math.Round(Math.Clamp(offset, -3, 3) * 8);
        if (frame == displayedFrame) return;
        if (!frames.TryGetValue(frame, out var handle))
        {
            using var bitmap = new Bitmap(canvasSize.Width, canvasSize.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(scaledRobot, new RectangleF(4, 4 + frame / 8f, scaledRobot.Width, scaledRobot.Height));
            }
            handle = bitmap.GetHbitmap(Color.FromArgb(0)); frames.Add(frame, handle);
        }
        var previous = SelectObject(memory, handle);
        if (originalBitmap == IntPtr.Zero) originalBitmap = previous;
        var dc = GetDC(IntPtr.Zero);
        try
        {
            var destination = window.Location; var size = window.Size; var source = Point.Empty;
            var blend = new Blend { Alpha = 255, Format = 1 };
            if (!UpdateLayeredWindow(window.Handle, dc, ref destination, ref size, memory, ref source, 0, ref blend, 2))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            displayedFrame = frame;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }
    public void Dispose()
    {
        if (memory != IntPtr.Zero)
        {
            if (originalBitmap != IntPtr.Zero) SelectObject(memory, originalBitmap);
            foreach (var bitmap in frames.Values) DeleteObject(bitmap);
            DeleteDC(memory);
        }
        frames.Clear(); scaledRobot?.Dispose(); scaledRobot = null;
        memory = IntPtr.Zero; originalBitmap = IntPtr.Zero; displayedFrame = int.MinValue;
    }
}
