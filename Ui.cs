// What every window shares: colours that follow Windows, the window frame, questions, the folder picker and file thumbnails.
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

static class Theme
{
    public static bool? ForceDark = null; // for screenshots; null follows Windows
    static bool dark;

    public static Application Start()
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; // on some PCs (seen with a virtual display) graphics card drawing leaves WPF windows blank
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Theme.xaml"))
            app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(xaml));
        Apply();
        SystemEvents.UserPreferenceChanged += delegate { app.Dispatcher.BeginInvoke(new Action(Apply)); };
        return app;
    }

    static object Setting(string path, string name) { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\" + path, name, null); }

    public static void Apply()
    {
        dark = ForceDark ?? Equals(Setting(@"Themes\Personalize", "AppsUseLightTheme"), 0);
        // Windows stores eight shades of the accent colour, light to dark. These two are the ones its own buttons use.
        var shades = Setting(@"Explorer\Accent", "AccentPalette") as byte[];
        int at = dark ? 4 : 16;
        var accent = shades != null && shades.Length >= 32 ? Color.FromRgb(shades[at], shades[at + 1], shades[at + 2]) : dark ? Color.FromRgb(0x60, 0xCD, 0xFF) : Color.FromRgb(0, 0x5F, 0xB8);

        Set("Back", 0xFFFFFF, 0x272727);  // content
        Set("Base", 0xF3F3F3, 0x1C1C1C);  // the frame around it: menus, file list, button strip
        Set("Line", 0xE4E4E4, 0x353535);
        Set("Field", 0xFFFFFF, 0x303030);
        Set("Button", 0xFDFDFD, 0x363636);
        Set("Popup", 0xFFFFFF, 0x2E2E2E);
        Set("Hover", 0xF5F5F5, 0x2F2F2F);
        Set("Selected", 0xE2E2E2, 0x3A3A3A);
        Set("Border", 0xD0D0D0, 0x4A4A4A);
        Set("Outline", 0x858585, 0x9A9A9A);
        Set("Thumb", 0x8A8A8A, 0x9A9A9A);
        Set("Text", 0x1A1A1A, 0xF2F2F2);
        Set("Muted", 0x616161, 0xABABAB);
        Set("Error", 0xB3261E, 0xFFA39B);
        Set("Accent", accent);
        Set("OnAccent", dark ? Colors.Black : Colors.White);
        if (SystemParameters.HighContrast)
        {
            foreach (string key in new[] { "Back", "Base", "Field", "Popup" }) Set(key, SystemColors.WindowColor);
            foreach (string key in new[] { "Border", "Line", "Outline", "Thumb", "Text", "Muted", "Error" }) Set(key, SystemColors.WindowTextColor);
            foreach (string key in new[] { "Hover", "Selected", "Button" }) Set(key, SystemColors.ControlColor);
            Set("Accent", SystemColors.HighlightColor);
            Set("OnAccent", SystemColors.HighlightTextColor);
        }
        foreach (Window w in Application.Current.Windows) Frame(w);
    }

    static void Set(string key, int light, int darkColor)
    {
        int c = dark ? darkColor : light;
        Set(key, Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
    }

    static void Set(string key, Color color) { Application.Current.Resources[key] = new SolidColorBrush(color); }

    // Title bar in the window's own colour. Windows 10 ignores the second call.
    public static void Frame(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var back = ((SolidColorBrush)window.Background).Color;
        int on = dark ? 1 : 0, color = back.R | back.G << 8 | back.B << 16;
        DwmSetWindowAttribute(handle, 20, ref on, 4);
        DwmSetWindowAttribute(handle, 35, ref color, 4);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

class BaseForm : Window
{
    protected BaseForm()
    {
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display); // sharper small text
        SetResourceReference(BackgroundProperty, "Back");
        SetResourceReference(ForegroundProperty, "Text");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SourceInitialized += delegate { Theme.Frame(this); };
        ContentRendered += delegate { Theme.Frame(this); }; // Windows can drop the colour set before the window shows
    }

    // From a worker thread; the window may already be gone.
    protected void Ui(Action action) { Dispatcher.BeginInvoke(action); }

    protected void AsDialog(Window owner)
    {
        Owner = owner;
        if (owner != null) { WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false; }
        SourceInitialized += delegate
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -16, GetWindowLong(handle, -16) & ~0x30000); // no minimize or maximize
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 1); // dialog frame: no icon
            SendMessage(handle, 0x80, (IntPtr)0, IntPtr.Zero);
            SendMessage(handle, 0x80, (IntPtr)1, IntPtr.Zero);
        };
    }

    // Content above, buttons on a strip below.
    protected static DockPanel WithButtons(UIElement content, UIElement buttons)
    {
        var strip = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 16, 24, 16), Child = buttons };
        strip.SetResourceReference(Border.BackgroundProperty, "Base");
        strip.SetResourceReference(Border.BorderBrushProperty, "Line");
        var body = new DockPanel();
        DockPanel.SetDock(strip, Dock.Bottom);
        body.Children.Add(strip);
        body.Children.Add(content);
        return body;
    }

    protected static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text };
        block.SetResourceReference(StyleProperty, "MutedText");
        return block;
    }

    protected static Button Primary(string text)
    {
        var button = new Button { Content = text };
        button.SetResourceReference(StyleProperty, "Primary");
        return button;
    }

    protected static T Named<T>(T control, string name) where T : DependencyObject
    {
        AutomationProperties.SetName(control, name);
        return control;
    }

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
}

class Message : BaseForm
{
    Message(Window owner, string title, string text, string action)
    {
        Title = title;
        AsDialog(owner);
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = action == null ? "Close" : "Cancel", IsCancel = true, IsDefault = true };
        if (action != null)
        {
            var yes = Primary(action);
            yes.Margin = new Thickness(0, 0, 8, 0);
            yes.Click += delegate { DialogResult = true; };
            buttons.Children.Add(yes);
        }
        buttons.Children.Add(cancel);
        Content = WithButtons(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24, 12, 24, 24) }, buttons);
        Loaded += delegate { cancel.Focus(); };
    }

    public static bool Ask(Window owner, string title, string text, string action) { return new Message(owner, title, text, action).ShowDialog() == true; }
    public static void Show(Window owner, string title, string text) { new Message(owner, title, text, null).ShowDialog(); }
}

static class Shell
{
    // The current Windows folder picker; .NET Framework only wraps the old tree one.
    public static string PickFolder(Window owner, string start)
    {
        var dialog = (IFileDialog)new FileOpenDialog();
        dialog.SetOptions(0x20 | 0x40); // folders only, on disk
        IShellItem item;
        Guid id = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(start, IntPtr.Zero, ref id, out item) == 0) dialog.SetFolder(item);
        if (dialog.Show(new WindowInteropHelper(owner).Handle) != 0) return null;
        string path;
        dialog.GetResult(out item);
        item.GetDisplayName(0x80058000, out path);
        return path;
    }

    // The picture Explorer shows for the file, or null.
    public static BitmapSource Thumbnail(string file, int size)
    {
        IShellItem item;
        Guid id = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(file, IntPtr.Zero, ref id, out item) != 0) return null;
        IntPtr bitmap;
        if (((IShellItemImageFactory)item).GetImage(new PixelSize { Width = size, Height = size }, 0, out bitmap) != 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DeleteObject(bitmap); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PixelSize { public int Width, Height; }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    class FileOpenDialog { }

    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex(); void Advise(); void Unadvise();
        void SetOptions(uint options);
        void GetOptions(); void SetDefaultFolder();
        void SetFolder(IShellItem folder);
        void GetFolder(); void GetCurrentSelection(); void SetFileName(); void GetFileName(); void SetTitle(); void SetOkButtonLabel(); void SetFileNameLabel();
        void GetResult(out IShellItem item);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(); void GetParent();
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(PixelSize size, int flags, out IntPtr bitmap); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItem item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
}
