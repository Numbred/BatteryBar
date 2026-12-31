// Fenêtre de réglages (WPF). L'apparence est dans Reglages.xaml, embarqué dans l'exe.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Screen = System.Windows.Forms.Screen;

[assembly: System.Reflection.AssemblyProduct("BatteryBar")]
[assembly: System.Reflection.AssemblyTitle("BatteryBar")]
[assembly: System.Reflection.AssemblyCopyright("GPL-3.0, Numbred")]
[assembly: System.Reflection.AssemblyVersion("1.0.1.0")] // doit suivre l'étiquette de version Git
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")] // active la netteté par écran de WPF

static class Theme
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);
    public static void Dwm(IntPtr h, int attribute, int value) { DwmSetWindowAttribute(h, attribute, ref value, 4); }

    static bool Light(string value) { return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", value, 0) ?? 0) == 1; }
    public static bool BarLight { get { return Light("SystemUsesLightTheme"); } }
    public static bool AppLight { get { return Light("AppsUseLightTheme"); } }

    // Nuance de la couleur d'accentuation que Windows réserve à chaque thème
    static Color Accent(bool light)
    {
        var p = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) as byte[];
        int i = (light ? 4 : 1) * 4;
        return p != null && p.Length >= 32 ? Color.FromRgb(p[i], p[i + 1], p[i + 2]) : light ? Color.FromRgb(0, 95, 184) : Color.FromRgb(96, 205, 255);
    }

    public static SolidColorBrush Brush(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    public static void Apply(ResourceDictionary r, bool light, bool barLight)
    {
        Action<string, string, string> set = (k, dark, clear) => r[k] = Brush(light ? clear : dark);
        set("Bg", "#202020", "#F3F3F3"); set("Card", "#2B2B2B", "#FFFFFF"); set("Flyout", "#2C2C2C", "#FCFCFC"); set("Control", "#383838", "#E9E9E9"); set("Hover", "#22FFFFFF", "#12000000");
        set("Text", "#FFFFFF", "#1A1A1A"); set("Text2", "#C5C5C5", "#5C5C5C"); set("Stroke", "#8A8A8A", "#8A8A8A"); set("Line", "#1AFFFFFF", "#14000000");
        set("Track", "#454545", "#DDDDDD"); set("Scroll", "#8A8A8A", "#8A8A8A"); set("OnAccent", "#000000", "#FFFFFF"); set("Low", "#FF99A4", "#C42B1C");
        var a = new SolidColorBrush(Accent(light)); a.Freeze(); r["Accent"] = a;
        Action<string, string, string> bar = (k, dark, clear) => r[k] = Brush(barLight ? clear : dark);
        bar("Bar", "#1C1C1C", "#E9EDF2"); bar("BarCard", "#2E2E2E", "#F8FAFC"); bar("BarHover", "#3D3D3D", "#FFFFFF"); bar("BarText", "#FFFFFF", "#1A1A1A"); bar("BarText2", "#C5C5C5", "#5C5C5C"); bar("BarLow", "#FF99A4", "#C42B1C");
    }
}

// Ce qu'affiche une ligne ou une carte. Modifier Name ou Shown enregistre aussitôt.
class Row : INotifyPropertyChanged
{
    public class Look { public string Glyph { get; set; } public Brush Tint { get; set; } public Brush LevelBrush { get; set; } public Visibility PadVisibility { get; set; } }

    readonly ResourceDictionary theme; readonly Action changed; public Device D; string state = "";
    public event PropertyChangedEventHandler PropertyChanged;
    public Row(Device d, ResourceDictionary theme, Action changed) { this.theme = theme; this.changed = changed; D = d; }

    public void Update(Device d, bool force)
    {
        D = d;
        string s = d.Level + d.Charging + d.Stale + d.Connected + Config.NameOf(d) + Config.IconOf(d) + Config.ColorOf(d) + Config.Hidden.Contains(d.Id);
        if (s == state && !force) return;
        state = s;
        if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(null)); // tout relire
    }

    bool Low { get { return D.Connected && D.Percent <= 20 && !D.Charging; } }
    Brush Own { get { var c = Config.ColorOf(D); return c == null ? null : new SolidColorBrush(Color.FromRgb(c.Value.R, c.Value.G, c.Value.B)); } }
    public string Name { get { return Config.NameOf(D); } set { Config.Rename(D, value); changed(); } }
    public bool Shown { get { return !Config.Hidden.Contains(D.Id); } set { if (value) Config.Hidden.Remove(D.Id); else Config.Hidden.Add(D.Id); Config.Save(); changed(); } }
    public string Level { get { return D.Connected ? D.Level : ""; } }
    public string Detail { get { return !D.Connected ? "Non connecté" : D.Charging ? "  en charge" : D.Stale ? "  en veille" : ""; } }
    public string Glyph { get { string i = Config.IconOf(D); return i == Batteries.Pad ? "" : i; } }
    public Visibility PadVisibility { get { return Glyph == "" ? Visibility.Visible : Visibility.Collapsed; } }
    public Brush Tint { get { return Own ?? (Brush)theme["Text"]; } }
    public Brush LevelBrush { get { return (Brush)theme[Low ? "Low" : "Text"]; } }
    public Brush GaugeBrush { get { return Low ? (Brush)theme["Low"] : Own ?? (Brush)theme["Accent"]; } }
    public double Gauge { get { return D.Percent <= 0 ? 0 : Math.Max(6, D.Percent); } }
    public Visibility GaugeVisibility { get { return D.Connected ? Visibility.Visible : Visibility.Hidden; } }
    public string LookLabel { get { return "Icône et couleur de " + Name; } }
    public string ShowLabel { get { return "Afficher " + Name; } }
    public Look Bar { get { return new Look { Glyph = Glyph, PadVisibility = PadVisibility, LevelBrush = (Brush)theme[Low ? "BarLow" : "BarText"], Tint = Own ?? (Brush)theme[Low ? "BarLow" : "BarText"] }; } }
}

// Glisser-déposer sur la réplique de la barre : les autres cartes s'écartent pendant le déplacement.
class Board
{
    const double W = 136, H = 52;
    readonly Canvas canvas; readonly ScrollViewer scroll; readonly Action<Row, int> move;
    readonly Dictionary<string, ContentControl> cards = new Dictionary<string, ContentControl>();
    readonly DispatcherTimer edge = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
    List<Row> items = new List<Row>(); int rows = 1, start; ContentControl held; Point grab; bool dragging;
    public bool Busy { get { return dragging; } }
    public IEnumerable<Row> Items { get { return items; } }

    public Board(Canvas canvas, ScrollViewer scroll, Action<Row, int> move)
    {
        this.canvas = canvas; this.scroll = scroll; this.move = move;
        scroll.PreviewMouseWheel += (s, e) => { scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta); e.Handled = true; };
        edge.Tick += delegate
        {
            double x = Mouse.GetPosition(scroll).X, step = x < 40 ? -12 : x > scroll.ActualWidth - 40 ? 12 : 0;
            if (step != 0) { scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + step); DragTo(Mouse.GetPosition(canvas)); }
        };
    }

    int Rows { get { return Math.Max(1, Math.Min(rows, items.Count)); } }
    Point Slot(int i) { return new Point(i / Rows * W, i % Rows * H); }

    public void Fill(List<Row> list, int rows)
    {
        if (dragging) return;
        bool reuse = cards.Count > 0; items = list; this.rows = rows;
        foreach (var id in cards.Keys.Where(k => list.All(r => r.D.Id != k)).ToList()) { canvas.Children.Remove(cards[id]); cards.Remove(id); }
        foreach (var r in list)
        {
            ContentControl c; bool isNew = !cards.TryGetValue(r.D.Id, out c);
            if (isNew) { cards[r.D.Id] = c = NewCard(); canvas.Children.Add(c); }
            c.Content = r; AutomationProperties.SetName(c, r.Name + ", " + r.Level);
            Place(c, Slot(list.IndexOf(r)), reuse && !isNew);
        }
        Resize();
    }

    void Resize() { canvas.Width = (items.Count + Rows - 1) / Rows * W; canvas.Height = items.Count == 0 ? 0 : Rows * H; }

    ContentControl NewCard()
    {
        var c = new ContentControl { ContentTemplate = (DataTemplate)canvas.FindResource("CardView"), FocusVisualStyle = (Style)canvas.FindResource("Focus"), Focusable = true, Cursor = Cursors.Hand };
        c.MouseLeftButtonDown += (s, e) => { Grab(c, e.GetPosition(canvas)); c.CaptureMouse(); e.Handled = true; };
        c.MouseMove += (s, e) => { if (held == c) DragTo(e.GetPosition(canvas)); };
        c.MouseLeftButtonUp += delegate { Drop(); c.ReleaseMouseCapture(); };
        c.LostMouseCapture += delegate { Drop(); };
        c.PreviewKeyDown += (s, e) =>
        {
            int step = e.Key == Key.Left ? -Rows : e.Key == Key.Right ? Rows : e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
            if (step == 0) return;
            e.Handled = true;
            int from = items.IndexOf((Row)c.Content), to = Math.Max(0, Math.Min(items.Count - 1, from + step));
            if (to == from) return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) { cards[items[to].D.Id].Focus(); return; }
            Shift(from, to); move((Row)c.Content, to); c.BringIntoView();
        };
        return c;
    }

    public void Grab(ContentControl c, Point p) { held = c; c.Focus(); var at = Slot(start = items.IndexOf((Row)c.Content)); grab = new Point(p.X - at.X, p.Y - at.Y); }

    public void DragTo(Point p)
    {
        if (held == null) return;
        int from = items.IndexOf((Row)held.Content); var home = Slot(from);
        if (!dragging && Math.Abs(p.X - grab.X - home.X) + Math.Abs(p.Y - grab.Y - home.Y) < 5) return;
        if (!dragging) { dragging = true; edge.Start(); Panel.SetZIndex(held, 1); held.Opacity = 0.9; }
        Place(held, new Point(p.X - grab.X, p.Y - grab.Y), false);
        int col = Math.Max(0, Math.Min((int)(p.X / W), (items.Count - 1) / Rows)), row = Math.Max(0, Math.Min((int)(p.Y / H), Rows - 1));
        int to = Math.Min(col * Rows + row, items.Count - 1);
        if (to != from) Shift(from, to);
    }

    void Shift(int from, int to)
    {
        var r = items[from]; items.RemoveAt(from); items.Insert(to, r);
        for (int i = 0; i < items.Count; i++) { var c = cards[items[i].D.Id]; if (!dragging || c != held) Place(c, Slot(i), true); }
    }

    public void Drop()
    {
        if (held == null) return;
        var c = held; held = null; edge.Stop();
        if (!dragging) return;
        dragging = false; c.Opacity = 1; Panel.SetZIndex(c, 0);
        int to = items.IndexOf((Row)c.Content); Place(c, Slot(to), true);
        if (to != start) move((Row)c.Content, to);
    }

    static void Place(UIElement e, Point p, bool animate)
    {
        foreach (var a in new[] { new { P = Canvas.LeftProperty, V = p.X }, new { P = Canvas.TopProperty, V = p.Y } })
        {
            double now = (double)e.GetValue(a.P);
            if (animate && SystemParameters.ClientAreaAnimation && !double.IsNaN(now))
            {
                if (now != a.V) e.BeginAnimation(a.P, new DoubleAnimation(now, a.V, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else { e.BeginAnimation(a.P, null); e.SetValue(a.P, a.V); }
        }
    }
}

class Settings
{
    // 3 nuances de 8 teintes : claires, vives, profondes
    static readonly string[] Palette = {
        "#FFFFFF", "#FFB3AE", "#FFD3A3", "#FFEB99", "#B8F0C0", "#A6EDE7", "#B3D7FF", "#DCC9FF",
        "#A6A6A6", "#FF5A52", "#FF9F2E", "#FFD83D", "#4CD964", "#2ED3C6", "#4DA3FF", "#A97BFF",
        "#4A4A4A", "#C4281F", "#C26A00", "#A88400", "#1E8E36", "#0E8379", "#1A63BF", "#D63C96" };

    public readonly Window Window; public readonly Board Board;
    readonly Func<List<Device>> source; readonly Func<int> overflow; readonly Action changed;
    readonly Dictionary<string, Row> known = new Dictionary<string, Row>();
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    readonly Popup look; readonly TextBox hex; Row editing; string theme = "", layout = "";

    T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

    public Settings(Func<List<Device>> source, Func<int> overflow, Func<string> currentScreen, Action changed)
    {
        this.source = source; this.overflow = overflow; this.changed = changed;
        using (var s = typeof(Settings).Assembly.GetManifestResourceStream("Reglages.xaml")) Window = (Window)XamlReader.Load(s);
        Board = new Board(Get<Canvas>("bar"), Get<ScrollViewer>("barScroll"), (r, i) => { Config.Move(source(), r.D, i); changed(); Refresh(); });
        look = Get<Popup>("look"); hex = Get<TextBox>("hex");

        for (int i = 1; i <= 3; i++) { int n = i; Segment("rows", n.ToString(), n == 1 ? "1 ligne" : n + " lignes", Config.Rows == n, () => { Config.Rows = n; Config.Save(); changed(); Refresh(); }); }
        foreach (var sc in Screen.AllScreens)
        {
            string id = sc.DeviceName;
            Segment("screens", id.Replace(@"\\.\DISPLAY", "") + (sc.Primary ? " (principal)" : ""), "Écran " + id.Replace(@"\\.\DISPLAY", ""), id == currentScreen(), () => { Config.Screen = id; Config.Save(); changed(); });
        }
        var auto = Get<CheckBox>("auto"); auto.IsChecked = AutoStart.On;
        auto.Click += delegate { AutoStart.On = auto.IsChecked == true; };

        BuildLook();
        Window.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
        {
            var b = e.OriginalSource as Button;
            if (b != null && (b.Tag as string) == "look") OpenLook((Row)b.DataContext, b);
        }));
        Window.PreviewKeyDown += (s, e) =>
        {
            var t = Keyboard.FocusedElement as TextBox;
            if (t == null || t == hex || (e.Key != Key.Enter && e.Key != Key.Escape)) return;
            if (e.Key == Key.Escape) t.GetBindingExpression(TextBox.TextProperty).UpdateTarget();
            t.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); e.Handled = true; // quitter le champ enregistre
        };
        Window.PreviewMouseLeftButtonDown += (s, e) => // premier clic dans un champ : tout sélectionner, pour taper directement
        {
            var o = e.OriginalSource as DependencyObject;
            while (o is Visual && !(o is TextBox)) o = VisualTreeHelper.GetParent(o);
            var t = o as TextBox;
            if (t != null && !t.IsKeyboardFocused) { t.Focus(); t.SelectAll(); e.Handled = true; }
        };
        Window.MouseDown += delegate { Keyboard.ClearFocus(); };
        Window.SourceInitialized += delegate { theme = ""; Refresh(); };
        Window.Closed += delegate { timer.Stop(); };
        timer.Tick += delegate { Refresh(); };
        timer.Start(); Refresh();
    }

    void Segment(string panel, string text, string label, bool on, Action pick)
    {
        var r = new RadioButton { Content = text, IsChecked = on, GroupName = panel, Style = (Style)Window.FindResource("Segment") };
        AutomationProperties.SetName(r, label);
        r.Checked += delegate { pick(); };
        Get<StackPanel>(panel).Children.Add(r);
    }

    void BuildLook()
    {
        for (int i = 1; i < Batteries.Icons.GetLength(0); i++)
        {
            string icon = Batteries.Icons[i, 1], name = Batteries.Icons[i, 0];
            var b = new Button { Style = (Style)Window.FindResource("Quiet"), Width = 32, Height = 32, ToolTip = name };
            var g = new ContentControl { ContentTemplate = (DataTemplate)Window.FindResource("Glyph"), Focusable = false };
            b.Content = g; b.Tag = g; AutomationProperties.SetName(b, name);
            b.Click += delegate { Config.SetIcon(editing.D, icon); LookChanged(); };
            Get<WrapPanel>("icons").Children.Add(b);
        }
        foreach (var c in Palette)
        {
            string code = c;
            var b = new Button { Style = (Style)Window.FindResource("Quiet"), Width = 32, Height = 32, ToolTip = code, Content = new System.Windows.Shapes.Ellipse { Width = 22, Height = 22, Fill = Theme.Brush(code), Stroke = Theme.Brush("#66808080"), StrokeThickness = 1 } };
            AutomationProperties.SetName(b, "Couleur " + code);
            b.Click += delegate { SetColor(code); };
            Get<WrapPanel>("colors").Children.Add(b);
        }
        hex.TextChanged += delegate { string t = hex.Text.StartsWith("#") ? hex.Text : "#" + hex.Text; if (hex.IsKeyboardFocused && Regex.IsMatch(t, "^#[0-9A-Fa-f]{6}$")) SetColor(t); };
        Get<Button>("reset").Click += delegate { Config.SetIcon(editing.D, ""); Config.SetColor(editing.D, null); LookChanged(); };
    }

    void SetColor(string code) { Config.SetColor(editing.D, System.Drawing.ColorTranslator.FromHtml(code)); LookChanged(); }
    public void OpenLook(Row r, UIElement target) { editing = r; LookChanged(); look.PlacementTarget = target; look.IsOpen = true; }

    void LookChanged()
    {
        changed(); Refresh();
        int i = 1; string current = Config.IconOf(editing.D); var c = Config.ColorOf(editing.D);
        foreach (Button b in Get<WrapPanel>("icons").Children)
        {
            string icon = Batteries.Icons[i++, 1]; bool on = icon == current;
            b.SetResourceReference(Control.BackgroundProperty, on ? "Control" : "Flyout");
            ((ContentControl)b.Tag).Content = new Row.Look { Glyph = icon == Batteries.Pad ? "" : icon, PadVisibility = icon == Batteries.Pad ? Visibility.Visible : Visibility.Collapsed, Tint = on ? editing.Tint : (Brush)Window.Resources["Text"] };
        }
        if (!hex.IsKeyboardFocused) hex.Text = c == null ? "" : "#" + c.Value.R.ToString("X2") + c.Value.G.ToString("X2") + c.Value.B.ToString("X2");
        i = 0;
        foreach (Button b in Get<WrapPanel>("colors").Children)
            b.SetResourceReference(Control.BackgroundProperty, c != null && Palette[i++] == "#" + c.Value.R.ToString("X2") + c.Value.G.ToString("X2") + c.Value.B.ToString("X2") ? "Stroke" : "Flyout");
    }

    static string S(int n) { return n > 1 ? "s" : ""; }

    public void Refresh()
    {
        bool light = Theme.AppLight, barLight = Theme.BarLight; string t = light + "|" + barLight; bool themed = t != theme;
        if (themed)
        {
            theme = t; Theme.Apply(Window.Resources, light, barLight);
            var h = new WindowInteropHelper(Window).Handle;
            if (h != IntPtr.Zero) { Theme.Dwm(h, 20, light ? 0 : 1); Theme.Dwm(h, 35, light ? 0xF3F3F3 : 0x202020); } // barre de titre assortie
        }
        Get<TextBlock>("clock").Text = DateTime.Now.ToShortTimeString(); Get<TextBlock>("date").Text = DateTime.Now.ToShortDateString();

        var all = source();
        foreach (var d in all)
        {
            Row r; if (!known.TryGetValue(d.Id, out r)) known[d.Id] = r = new Row(d, Window.Resources, () => { changed(); Refresh(); });
            r.Update(d, themed);
        }
        var shown = Config.Shown(all); int cut = Math.Min(overflow(), shown.Count);
        var hint = shown.Count < 2 ? "" : "Glisse les appareils pour changer leur ordre.";
        if (cut > 0) hint = "La barre est pleine : " + cut + " appareil" + S(cut) + " regroupé" + S(cut) + " dans « +" + cut + " »." + (Config.Rows < 3 ? " Ajoute une ligne pour en voir plus." : " Masque ceux dont tu n'as pas besoin.");
        Get<TextBlock>("hint").Text = hint; Get<TextBlock>("hint").Visibility = hint == "" ? Visibility.Hidden : Visibility.Visible; // garder la place : rien ne saute sous la souris
        Get<TextBlock>("empty").Text = shown.Count > 0 ? "" : all.Any(d => d.Percent >= 0 && d.Connected) ? "Rien à afficher. Active un appareil dans la liste." : "Aucune batterie détectée. Connecte un appareil en Bluetooth ou branche son dongle.";
        Get<TextBlock>("empty").Visibility = shown.Count > 0 ? Visibility.Collapsed : Visibility.Visible; // même vide, il bloquerait les clics sur les cartes

        var sorted = Config.Sort(all).ToList();
        var on = sorted.Where(d => d.Percent >= 0 && d.Connected).ToList(); var off = sorted.Where(d => d.Percent >= 0 && !d.Connected).ToList(); var mute = sorted.Where(d => d.Percent < 0).ToList();
        string l = Config.Rows + "|" + string.Join(";", shown.Select(d => d.Id)) + "|" + string.Join(";", on.Concat(off).Concat(mute).Select(d => d.Id + d.Connected));
        if (l == layout || Board.Busy) return;
        var typing = Keyboard.FocusedElement as TextBox;
        if (typing != null && typing != hex && typing.IsKeyboardFocused && Window.IsActive) return; // saisie d'un nom en cours
        layout = l;
        Board.Fill(shown.Select(d => known[d.Id]).ToList(), Config.Rows);
        Section("on", "onBox", on); Section("off", "offBox", off); Section("mute", "muteBox", mute);
    }

    // Auto-test : un clic au centre de chaque commande ou carte visible doit l'atteindre, sans rien posé par-dessus.
    public void CheckClickable(Action<bool, string> check, string label)
    {
        var root = (FrameworkElement)Window.Content; var all = new List<FrameworkElement>(); int tested = 0;
        root.Measure(new Size(764, 621)); root.Arrange(new Rect(0, 0, 764, 621)); root.UpdateLayout();
        Action<DependencyObject> walk = null;
        walk = o => { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i) as FrameworkElement; if (c == null) continue; all.Add(c); walk(c); } };
        walk(root);
        foreach (var e in all.Where(x => x is ButtonBase && !(x is RepeatButton) || x is TextBox || x is ContentControl && x.Focusable && ((ContentControl)x).Content is Row))
        {
            var at = e.TransformToAncestor(root).Transform(new Point(e.ActualWidth / 2, e.ActualHeight / 2));
            bool visible = e.ActualWidth > 0;
            for (DependencyObject p = e; p != null && p != root; p = VisualTreeHelper.GetParent(p))
            {
                var f = p as FrameworkElement; if (f == null) continue;
                if (f.Visibility != Visibility.Visible) visible = false;
                if (f is ScrollViewer && !(e is TextBox && f.TemplatedParent == e) && !new Rect(f.RenderSize).Contains(root.TransformToDescendant(f).Transform(at))) visible = false; // hors de la zone défilée
            }
            if (!visible) continue;
            tested++;
            var hit = VisualTreeHelper.HitTest(root, at); var v = hit == null ? null : hit.VisualHit;
            check(v != null && (v == e || e.IsAncestorOf(v)), "clic bloqué (" + label + ") : " + AutomationProperties.GetName(e) + " par " + v);
        }
        check(tested >= 5, "commandes testées (" + label + ") : " + tested);
    }

    void Section(string list, string box, List<Device> devices)
    {
        var rows = devices.Select(d => known[d.Id]).ToList(); var c = Get<ItemsControl>(list); var old = c.ItemsSource as List<Row>;
        if (old == null || !old.SequenceEqual(rows)) c.ItemsSource = rows;
        Get<FrameworkElement>(box).Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
