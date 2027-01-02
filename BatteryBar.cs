// BatteryBar : affiche la batterie des appareils à côté de l'horloge de la barre des tâches.
// Clic sur le widget : fenêtre de réglages. Clic droit : menu rapide. Compiler avec build.cmd.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

class Device
{
    public string Id, Name, Icon;
    public int Percent; // -1 : périphérique vu, mais batterie non lisible
    public bool Connected, Charging, Stale; // Stale : l'appareil dort, dernière valeur connue
    public bool Approx;     // l'appareil ne donne que des paliers ou une tension
    public string Source;   // VID_xxxx&PID_xxxx du dongle, pour les appareils lus par marque
    public DateTime Seen;
    public Device Copy() { return (Device)MemberwiseClone(); }
    public string Level { get { return (Approx ? "~" : "") + Percent + " %"; } }
}

static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct PropKey { public Guid G; public uint Pid; public PropKey(string g, uint p) { G = new Guid(g); Pid = p; } }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct PT { public int X, Y; public PT(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte Op, Flags, Alpha, Format; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_ID_List_SizeW(out int len, string filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_ID_ListW(string filter, char[] buf, int len, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Locate_DevNodeW(out uint inst, string id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_DevNode_PropertyW(uint inst, ref PropKey key, out uint type, byte[] buf, ref int size, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid g, string id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_Interface_ListW(ref Guid g, string id, char[] buf, int len, int flags);
    [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
    [DllImport("hid.dll")] public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern SafeFileHandle CreateFileW(string p, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pos, ref Size size, IntPtr src, ref PT srcPos, int key, ref BLEND b, int flags);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
}

static class Batteries
{
    public const string Pad = "\uE7FC"; // dessinée par PadIcon, le glyphe Windows est peu lisible
    const string Mouse = "\uE962", Headphones = "\uE7F6", Keyboard = "\uE765", Other = "\uE83F";

    public static readonly string[,] Icons = {
        { "Automatique", "" }, { "Souris", Mouse }, { "Clavier", Keyboard }, { "Manette", Pad }, { "Casque", Headphones },
        { "Enceinte", "\uE7F5" }, { "Téléphone", "\uE8EA" }, { "Stylet", "\uE76D" }, { "Batterie", Other } };

    static Native.PropKey KBattery = new Native.PropKey("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
    static Native.PropKey KConnected = new Native.PropKey("83DA6326-97A6-4088-9453-A1923F573B29", 15);
    static Native.PropKey KContainer = new Native.PropKey("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C", 2);
    static Native.PropKey KName = new Native.PropKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);
    static Native.PropKey KDesc = new Native.PropKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 2);
    static Native.PropKey KClass = new Native.PropKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 9);

    static Native.PropKey KProduct = new Native.PropKey("540B947E-8B40-45BC-A8A2-6A0B894CBDA2", 4);
    static readonly Guid Computer = new Guid("00000000-0000-0000-FFFF-FFFFFFFFFFFF");

    class Node { public string Id, Name, Class, Product; public Guid Container; public int Battery = -1; public bool? Connected; }

    static byte[] Prop(uint inst, Native.PropKey key)
    {
        uint type; int size = 1024; var buf = new byte[size];
        if (Native.CM_Get_DevNode_PropertyW(inst, ref key, out type, buf, ref size, 0) != 0 || size == 0) return null;
        Array.Resize(ref buf, size);
        return buf;
    }
    static string Str(byte[] b) { return b == null ? "" : Encoding.Unicode.GetString(b).TrimEnd('\0').Trim(); }

    static List<Node> Nodes()
    {
        const int Present = 0x100;
        int len; var list = new List<Node>();
        if (Native.CM_Get_Device_ID_List_SizeW(out len, null, Present) != 0) return list;
        var buf = new char[len];
        if (Native.CM_Get_Device_ID_ListW(null, buf, len, Present) != 0) return list;
        foreach (var id in new string(buf).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
        {
            uint inst;
            if (Native.CM_Locate_DevNodeW(out inst, id, 0) != 0) continue;
            var n = new Node { Id = id, Name = Str(Prop(inst, KName)), Class = Str(Prop(inst, KClass)), Product = Str(Prop(inst, KProduct)) };
            if (n.Name == "") n.Name = Str(Prop(inst, KDesc));
            var c = Prop(inst, KContainer); if (c != null && c.Length == 16) n.Container = new Guid(c);
            var b = Prop(inst, KBattery); if (b != null && b[0] <= 100) n.Battery = b[0];
            var k = Prop(inst, KConnected); if (k != null) n.Connected = k[0] != 0;
            list.Add(n);
        }
        return list;
    }

    public static string IconFor(string name, IEnumerable<string> classes)
    {
        if (Regex.IsMatch(name, "controller|manette|gamepad|dualsense|dualshock|joy-con", RegexOptions.IgnoreCase)) return Pad;
        if (classes.Contains("Mouse")) return Mouse;
        if (classes.Contains("Keyboard")) return Keyboard;
        if (Regex.IsMatch(name, "enceinte|speaker|soundbar|soundlink|boom|flip|charge|pebble", RegexOptions.IgnoreCase)) return "\uE7F5";
        if (classes.Contains("MEDIA")) return Headphones;
        return Other;
    }

    // Tout ce que Windows connaît déjà : manettes, casques, souris, claviers Bluetooth...
    static IEnumerable<Device> FromWindows(List<Node> nodes)
    {
        // Le nœud qui porte la batterie n'est pas toujours celui qui porte l'état connecté : on regroupe par appareil physique.
        foreach (var g in nodes.Where(n => n.Container != Guid.Empty).GroupBy(n => n.Container))
        {
            var bat = g.FirstOrDefault(n => n.Battery >= 0);
            if (bat == null) continue;
            var main = g.FirstOrDefault(n => n.Id.Contains("\\DEV_")) ?? bat;
            yield return new Device
            {
                Id = g.Key.ToString(), Name = main.Name, Percent = bat.Battery,
                Connected = g.All(n => n.Connected == null) || g.Any(n => n.Connected == true),
                Icon = IconFor(main.Name, g.Select(n => n.Class))
            };
        }
    }

    // Branchés mais muets sur leur batterie (filaires, ou protocole propriétaire) : listés dans les réglages pour information.
    static IEnumerable<Device> Unreadable(List<Node> nodes, List<Device> read)
    {
        foreach (var g in nodes.Where(n => n.Container != Guid.Empty && n.Container != Computer).GroupBy(n => n.Container))
        {
            if (g.Any(n => n.Battery >= 0)) continue;
            if (read.Any(r => r.Source != null && g.Any(n => r.Source.Split('|').Any(s => n.Id.ToUpperInvariant().Contains(s))))) continue;
            if (g.Any(n => n.Id.StartsWith("USB\\") && n.Class == "Bluetooth")) continue; // l'adaptateur Bluetooth lui-même
            if (!g.Any(n => n.Id.StartsWith("USB\\") || n.Id.StartsWith("BTH"))) continue; // périphériques virtuels
            bool bluetooth = g.Any(n => n.Id.StartsWith("BTH"));
            if (bluetooth ? !g.Any(n => n.Connected == true) : !g.Any(n => n.Class == "Mouse" || n.Class == "Keyboard" || n.Class == "MEDIA")) continue;
            var main = g.FirstOrDefault(n => n.Id.Contains("\\DEV_")) ?? g.FirstOrDefault(n => n.Id.StartsWith("USB\\") && !n.Id.Contains("&MI_")) ?? g.First();
            string name = !bluetooth && main.Product != "" ? main.Product : main.Name;
            yield return new Device { Id = g.Key.ToString(), Name = name, Percent = -1, Connected = true, Icon = IconFor(name, g.Select(n => n.Class)) };
        }
    }

    // Protocole Razer (celui d'OpenRazer) : lecture seule, classe 0x07, 0x80 = niveau, 0x84 = en charge.
    public static byte[] RazerRequest(byte tx, byte cmd)
    {
        var r = new byte[91]; // octet 0 = report id
        r[2] = tx; r[6] = 2; r[7] = 7; r[8] = cmd;
        for (int i = 3; i < 89; i++) r[89] ^= r[i];
        return r;
    }
    public static int RazerPercent(byte raw) { return (int)Math.Round(raw * 100 / 255.0); }

    // Valeur 0-255, -1 = non géré, -2 = appareil endormi ou hors de portée
    static int RazerQuery(SafeFileHandle h, byte cmd)
    {
        int result = -1;
        foreach (byte tx in new byte[] { 0x1f, 0x3f, 0x9f, 0xff })
        {
            if (!Native.HidD_SetFeature(h, RazerRequest(tx, cmd), 91)) return result;
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(50);
                var o = new byte[91];
                if (!Native.HidD_GetFeature(h, o, 91)) break;
                if (o[7] != 7 || o[8] != cmd || o[1] < 2) continue; // occupé, ou réponse destinée à Synapse
                if (o[1] == 2) return o[10];
                if (o[1] == 4) result = -2;
                break;
            }
        }
        return result;
    }

    static List<Device> FromRazer(List<Node> nodes, List<Device> previous)
    {
        var found = new Dictionary<string, Device>();
        Guid g; int len; Native.HidD_GetHidGuid(out g);
        if (Native.CM_Get_Device_Interface_List_SizeW(out len, ref g, null, 0) != 0) return new List<Device>();
        var buf = new char[len];
        if (Native.CM_Get_Device_Interface_ListW(ref g, null, buf, len, 0) != 0) return new List<Device>();
        foreach (var path in new string(buf).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(path, "vid_1532&pid_([0-9a-f]{4})", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            string key = m.Value.ToUpperInvariant(), pid = m.Groups[1].Value.ToUpperInvariant();
            if (found.ContainsKey(key)) continue;
            using (var h = Native.CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) continue;
                int level = RazerQuery(h, 0x80);
                if (level <= 0 && level != -2) continue;
                var mine = nodes.Where(n => n.Id.ToUpperInvariant().Contains(key)).ToList();
                var named = mine.Where(n => n.Name.StartsWith("Razer ")).OrderBy(n => n.Class == "Mouse" || n.Class == "Keyboard" ? 0 : 1).FirstOrDefault();
                string name = named != null ? named.Name : mine.Select(n => n.Product).FirstOrDefault(x => x.StartsWith("Razer ")) ?? "Razer " + pid;
                // Identifiant par modèle : le câble et le dongle d'une même souris partagent nom, couleur et place.
                var d = new Device { Id = "razer-" + name, Source = key, Name = name, Connected = true, Icon = IconFor(name, mine.Select(n => n.Class)) };
                if (level > 0)
                {
                    if (found.Values.Any(x => x.Id == d.Id && !x.Stale)) d.Id += "-" + pid; // deux souris du même modèle, actives ensemble
                    d.Percent = RazerPercent((byte)level); d.Charging = RazerQuery(h, 0x84) == 1; d.Seen = DateTime.UtcNow;
                }
                else
                {
                    var old = previous.FirstOrDefault(x => x.Source == key);
                    d.Stale = true; d.Percent = old == null ? -1 : old.Percent; d.Seen = old == null ? DateTime.MinValue : old.Seen;
                }
                found[key] = d;
            }
        }
        return found.Values.ToList();
    }

    static string NameOf(List<Node> nodes, string source)
    {
        var mine = nodes.Where(n => n.Id.ToUpperInvariant().Contains(source)).ToList();
        var product = mine.FirstOrDefault(n => n.Id.StartsWith("USB\\") && !n.Id.Contains("&MI_") && n.Product != "");
        return product != null ? product.Product : mine.Count > 0 ? mine[0].Name : source;
    }
    static bool KnownBluetooth(List<Node> nodes, int vid, int pid)
    {
        string v = vid.ToString("X4"), p = pid.ToString("X4");
        return nodes.Any(n => n.Id.StartsWith("BTH") && Regex.IsMatch(n.Id, "VID&[0-9A-F]{4}" + v + "_PID&" + p, RegexOptions.IgnoreCase));
    }

    // Souris branchée en USB alors que son dongle est resté sur le PC : le dongle la croit endormie. On ne garde que la liaison active,
    // avec l'identité du dongle pour conserver ses réglages. Renvoie des copies : les listes d'origine servent à la lecture suivante.
    public static List<Device> Unify(List<Device> read)
    {
        var result = new List<Device>();
        foreach (var g in read.GroupBy(d => d.Name))
        {
            var live = g.Where(d => !d.Stale).ToList();
            var asleep = live.Count != 1 || live[0].Source == null ? new List<Device>() : g.Where(d => d.Stale && d.Source != live[0].Source).ToList();
            foreach (var d in g.Except(asleep)) result.Add(d.Copy());
            if (asleep.Count == 0) continue;
            var kept = result.Last(d => !d.Stale && d.Name == g.Key);
            kept.Id = asleep[0].Id;
            foreach (var d in asleep) { kept.Source += "|" + d.Source; d.Percent = kept.Percent; d.Approx = kept.Approx; d.Seen = kept.Seen; } // bonne valeur dès que le câble est retiré
        }
        return result;
    }

    static List<Device> razer = new List<Device>(), brands = new List<Device>();
    public static List<Device> Read(bool queryDongles)
    {
        var nodes = Nodes();
        if (queryDongles)
        {
            razer = FromRazer(nodes, razer);
            brands = Brands.Read(brands, s => NameOf(nodes, s));
        }
        var xbox = Brands.FromXInput((v, p) => KnownBluetooth(nodes, v, p)).ToList();
        var read = Unify(razer.Concat(brands).Concat(xbox).ToList());
        var all = FromWindows(nodes).Concat(read).Concat(Unreadable(nodes, read)).OrderBy(d => d.Name).ThenBy(d => d.Id).ToList();
        foreach (var twins in all.GroupBy(d => d.Name).Where(x => x.Count() > 1).ToList())
        {
            int i = 1; foreach (var d in twins.ToList()) d.Name += " (" + i++ + ")";
        }
        return all;
    }
}

static class Config
{
    static readonly string File_ = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.txt");
    public static volatile string Screen = "";
    public static readonly HashSet<string> Hidden = new HashSet<string>();
    static readonly List<string> order = new List<string>();
    public static int Rows = 1;
    public static bool Demo; // rien n'est écrit sur le disque

    static int Rank(Device d) { int i = order.IndexOf(d.Id); return i < 0 ? int.MaxValue : i; }
    public static IEnumerable<Device> Sort(IEnumerable<Device> all) { return all.OrderBy(Rank); }
    public static List<Device> Shown(IEnumerable<Device> all) { return Sort(all.Where(d => d.Percent >= 0 && d.Connected && !Hidden.Contains(d.Id))).ToList(); }
    // Place un appareil à la position voulue parmi ceux affichés ; les autres (déconnectés, masqués) gardent leur rang.
    public static void Move(List<Device> all, Device d, int position)
    {
        var shown = Shown(all).Select(x => x.Id).Where(id => id != d.Id).ToList();
        var full = Sort(all.Where(x => x.Percent >= 0)).Select(x => x.Id).ToList();
        full.AddRange(order.Where(id => !full.Contains(id)));
        full.Remove(d.Id);
        if (position < shown.Count) full.Insert(full.IndexOf(shown[position]), d.Id);
        else full.Insert(shown.Count == 0 ? 0 : full.IndexOf(shown.Last()) + 1, d.Id);
        order.Clear(); order.AddRange(full); Save();
    }
    static readonly Dictionary<string, string> names = new Dictionary<string, string>(), icons = new Dictionary<string, string>(), colors = new Dictionary<string, string>();
    public static bool FirstRun;
    public static string NameOf(Device d) { string v; return names.TryGetValue(d.Id, out v) ? v : d.Name; }
    public static string IconOf(Device d) { return IconChoice(d) == "" ? d.Icon : IconChoice(d); }
    public static string IconChoice(Device d) { string v; return icons.TryGetValue(d.Id, out v) ? v : ""; }
    public static void Rename(Device d, string name) { name = (name ?? "").Trim(); if (name == "" || name == d.Name) names.Remove(d.Id); else names[d.Id] = name; Save(); }
    public static void SetIcon(Device d, string icon) { if (icon == "") icons.Remove(d.Id); else icons[d.Id] = icon; Save(); }
    public static Color? ColorOf(Device d) { string v; return colors.TryGetValue(d.Id, out v) ? ColorTranslator.FromHtml(v) : (Color?)null; }
    public static void SetColor(Device d, Color? c) { if (c == null) colors.Remove(d.Id); else colors[d.Id] = Hex(c.Value); Save(); }
    static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
    static void Pair(Dictionary<string, string> into, string s) { int i = s.IndexOf('|'); if (i > 0 && i < s.Length - 1) into[s.Substring(0, i)] = s.Substring(i + 1); }
    public static void Load()
    {
        FirstRun = !File.Exists(File_);
        if (FirstRun) return;
        Parse(File.ReadAllLines(File_));
    }
    public static void Parse(string[] lines)
    {
        foreach (var l in lines)
            if (l.StartsWith("screen=")) Screen = l.Substring(7);
            else if (Regex.IsMatch(l, "^rows=[123]$")) Rows = l[5] - '0';
            else if (l.StartsWith("order=")) order.Add(l.Substring(6));
            else if (l.StartsWith("hide=")) Hidden.Add(l.Substring(5));
            else if (l.StartsWith("name=")) Pair(names, l.Substring(5));
            else if (l.StartsWith("icon=")) Pair(icons, l.Substring(5));
            else if (Regex.IsMatch(l, @"^color=.+\|#[0-9A-Fa-f]{6}$")) Pair(colors, l.Substring(6));
    }
    public static IEnumerable<string> Lines()
    {
        return new[] { "screen=" + Screen, "rows=" + Rows }.Concat(order.Select(o => "order=" + o)).Concat(Hidden.Select(h => "hide=" + h))
            .Concat(names.Select(n => "name=" + n.Key + "|" + n.Value)).Concat(icons.Select(n => "icon=" + n.Key + "|" + n.Value))
            .Concat(colors.Select(n => "color=" + n.Key + "|" + n.Value));
    }
    public static void Save()
    {
        if (Demo) return;
        try { File.WriteAllLines(File_, Lines()); }
        catch (Exception e) { MessageBox.Show("Réglages non enregistrés : " + e.Message, "BatteryBar"); }
    }
}

static class PadIcon
{
    // Silhouette de manette dans une grille de 20 x 20
    public static void Draw(Graphics g, Color c, float x, float y, float size)
    {
        var saved = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TranslateTransform(x, y);
        g.ScaleTransform(size / 20, size / 20);
        using (var body = new GraphicsPath(FillMode.Alternate)) // les figures internes deviennent des trous
        using (var fill = new SolidBrush(c))
        {
            body.AddBezier(5.5f, 3, 8, 4, 12, 4, 14.5f, 3);
            body.AddBezier(14.5f, 3, 18, 3, 20, 10, 20, 14.5f);
            body.AddBezier(20, 14.5f, 20, 18.5f, 17, 18, 14, 14);
            body.AddLine(14, 14, 6, 14);
            body.AddBezier(6, 14, 3, 18, 0, 18.5f, 0, 14.5f);
            body.AddBezier(0, 14.5f, 0, 10, 2, 3, 5.5f, 3);
            body.CloseFigure();
            body.AddPolygon(new[] { new PointF(4, 6), new PointF(6, 6), new PointF(6, 8), new PointF(8, 8), new PointF(8, 10), new PointF(6, 10),
                new PointF(6, 12), new PointF(4, 12), new PointF(4, 10), new PointF(2, 10), new PointF(2, 8), new PointF(4, 8) });
            foreach (var p in new[] { new PointF(13, 5), new PointF(13, 11), new PointF(10, 8), new PointF(16, 8) }) // Y A X B
                body.AddEllipse(p.X - 0.1f, p.Y - 0.1f, 2.2f, 2.2f);
            g.FillPath(fill, body);
        }
        g.Restore(saved);
    }
}

class Placement { public IntPtr Taskbar; public int Left, Right; } // espace libre entre les icônes et la zone horloge, relatif à la barre

// Fenêtre enfant de la barre des tâches : elle la suit (plein écran, masquage automatique).
class Widget : Control
{
    readonly IntPtr taskbar;
    public List<KeyValuePair<Rectangle, Device>> Zones = new List<KeyValuePair<Rectangle, Device>>();
    public Widget(IntPtr taskbar) { this.taskbar = taskbar; CreateHandle(); }
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.Parent = taskbar;
            p.Style = 0x40000000 | 0x10000000 | 0x04000000; // CHILD | VISIBLE | CLIPSIBLINGS
            p.ExStyle = 0x00080000 | 0x08000000;            // LAYERED | NOACTIVATE
            return p;
        }
    }

    public List<Device> Overflow = new List<Device>();

    public void Draw(List<Device> devices, int left, int right, bool light)
    {
        Native.RECT r; if (!Native.GetWindowRect(taskbar, out r)) return;
        float s = Native.GetDpiForWindow(taskbar) / 96f;
        using (var bmp = Render(devices, Config.Rows, r.B - r.T, s, right - left - (int)(8 * s), light, out Zones))
        {
            Overflow = devices.Skip(Zones.Count(z => z.Value != null)).ToList();
            Native.SetWindowPos(Handle, IntPtr.Zero, right - bmp.Width, 0, bmp.Width, bmp.Height, 0x0010 | 0x0040); // au-dessus, NOACTIVATE | SHOWWINDOW
            Push(bmp);
        }
    }

    public static void DrawIcon(Graphics g, string icon, Color c, float x, float middle, float size)
    {
        if (icon == Batteries.Pad) { PadIcon.Draw(g, c, x - size / 8, middle - size * 0.625f, size * 1.25f); return; }
        using (var f = new Font("Segoe Fluent Icons", size, GraphicsUnit.Pixel))
        using (var b = new SolidBrush(c))
        using (var fmt = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip })
            g.DrawString(icon, f, b, new RectangleF(x, middle - size + size / 16, size * 4, size * 2), fmt);
    }

    static bool IsLow(Device d) { return d.Percent <= 20 && !d.Charging; }

    public static Bitmap Render(List<Device> devices, int rows, int height, float s, int available, bool light, out List<KeyValuePair<Rectangle, Device>> zones)
    {
        rows = Math.Max(1, Math.Min(rows, devices.Count));
        float line = height / s / rows, icon = Math.Min(16, line * 0.75f) * s, pad = (rows == 1 ? 6 : 5) * s;
        Color fg = light ? Color.FromArgb(26, 26, 26) : Color.White, low = light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 120, 110);
        zones = new List<KeyValuePair<Rectangle, Device>>();
        using (var text = new Font("Segoe UI", Math.Min(12, line * 0.66f) * s, GraphicsUnit.Pixel))
        using (var fmt = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip })
        using (var probe = new Bitmap(1, 1))
        using (var pg = Graphics.FromImage(probe))
        {
            pg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Func<string, int> wide = t => (int)Math.Ceiling(pg.MeasureString(t, text, 9999, fmt).Width);
            float gap = icon * 1.3f, bolt = icon * 0.7f; // de l'icône au texte, et taille de l'éclair de charge
            List<Rectangle> cells; int shown = 0;
            if (devices.Count == 0) cells = new List<Rectangle> { new Rectangle(0, 0, (int)(pad * 2 + gap) + wide("–"), height) }; // garde un endroit où cliquer
            else cells = BarLayout.Compute(devices.Select(d => (int)(pad * 2 + gap + (d.Charging ? bolt * 1.2f : 0)) + wide(d.Level)).ToList(), rows, height, available, (int)(pad * 2) + wide("+" + devices.Count), out shown);
            var bmp = new Bitmap(cells.Max(c => c.Right), height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(1, 0, 0, 0)); // quasi invisible, mais capte la souris
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                Action<string, Color, float, Rectangle> write = (t, c, x, z) => { using (var b = new SolidBrush(c)) g.DrawString(t, text, b, new RectangleF(x, z.Y, 999 * s, z.Height), fmt); };
                for (int i = 0; i < cells.Count; i++)
                {
                    var z = cells[i]; var d = i < shown ? devices[i] : null;
                    zones.Add(new KeyValuePair<Rectangle, Device>(z, d));
                    if (d != null)
                    {
                        int alpha = d.Stale ? 130 : 255; var c = IsLow(d) ? low : fg;
                        DrawIcon(g, Config.IconOf(d), Color.FromArgb(alpha, Config.ColorOf(d) ?? c), z.X + pad, z.Y + z.Height / 2f, icon);
                        write(d.Level, Color.FromArgb(alpha, c), z.X + pad + gap, z);
                        if (d.Charging) DrawIcon(g, "\uE945", Color.FromArgb(alpha, light ? Color.FromArgb(15, 110, 15) : Color.FromArgb(108, 203, 95)), z.X + pad + gap + wide(d.Level) + bolt * 0.2f, z.Y + z.Height / 2f, bolt);
                    }
                    else if (devices.Count == 0) { DrawIcon(g, "\uE83F", Color.FromArgb(130, fg), z.X + pad, z.Y + z.Height / 2f, icon); write("–", Color.FromArgb(130, fg), z.X + pad + gap, z); }
                    else write("+" + (devices.Count - shown), devices.Skip(shown).Any(IsLow) ? low : fg, z.X + pad, z);
                }
            }
            return bmp;
        }
    }

    void Push(Bitmap bmp)
    {
        IntPtr screen = Native.GetDC(IntPtr.Zero), dc = Native.CreateCompatibleDC(screen), h = bmp.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(dc, h);
        try
        {
            var size = bmp.Size; var zero = new Native.PT(0, 0);
            var blend = new Native.BLEND { Alpha = 255, Format = 1 };
            Native.UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, dc, ref zero, 0, ref blend, 2);
        }
        finally { Native.SelectObject(dc, old); Native.DeleteObject(h); Native.DeleteDC(dc); Native.ReleaseDC(IntPtr.Zero, screen); }
    }
}

static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Exe { get { return "\"" + Application.ExecutablePath + "\""; } }
    public static bool On
    {
        get { return (string)Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, "BatteryBar", null) == Exe; }
        set { using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) if (value) k.SetValue("BatteryBar", Exe); else k.DeleteValue("BatteryBar", false); }
    }
}

// Menu contextuel aux couleurs de Windows 11
class MenuLook : ToolStripProfessionalRenderer
{
    readonly Color back, hover, text;
    public MenuLook(bool light) { back = light ? Color.FromArgb(249, 249, 249) : Color.FromArgb(44, 44, 44); hover = light ? Color.FromArgb(234, 234, 234) : Color.FromArgb(61, 61, 61); text = light ? Color.FromArgb(26, 26, 26) : Color.White; }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(back); }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected) return;
        using (var b = new SolidBrush(hover)) e.Graphics.FillRectangle(b, 4, 1, e.Item.Width - 8, e.Item.Height - 2);
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = text; base.OnRenderItemText(e); }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { TextRenderer.DrawText(e.Graphics, "\uE73E", new Font("Segoe Fluent Icons", 9), e.ImageRectangle, text); }
}

// Fenêtre jamais affichée : permet au menu de se fermer au clic ailleurs, et reçoit les branchements signalés par Windows.
class HiddenForm : Form
{
    public Action DevicesChanged;
    public HiddenForm() { ShowInTaskbar = false; }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0219 && DevicesChanged != null) DevicesChanged(); // WM_DEVICECHANGE
        base.WndProc(ref m);
    }
}

class App : ApplicationContext
{
    volatile List<Device> devices = new List<Device>();
    volatile Placement place;
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 500 };
    readonly HiddenForm owner = new HiddenForm();
    volatile bool devicesChanged;
    readonly ToolTip tip = new ToolTip();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly EventWaitHandle showSettings;
    Settings settings;
    Widget widget; IntPtr widgetBar; string drawn = "";

    readonly int demo;
    public App(EventWaitHandle showSettings, int demo)
    {
        this.demo = demo;
        this.showSettings = showSettings;
        var forced = owner.Handle;
        owner.DevicesChanged = () => devicesChanged = true; // lu au prochain passage : les rafales sont regroupées
        new Thread(Work) { IsBackground = true }.Start();
        timer.Tick += delegate { if (showSettings.WaitOne(0)) OpenSettings(); Refresh(); };
        timer.Start();
    }

    // Lectures lentes hors du thread d'interface : celui-ci partage sa file d'entrée avec l'Explorateur.
    void Work()
    {
        DateTime nextRead = DateTime.MinValue, nextRazer = DateTime.MinValue;
        int settle = 20; // au démarrage de Windows, Synapse occupe la souris ou elle dort encore : on relit pendant une minute
        while (true)
        {
            try
            {
                place = Locate();
                bool changed = devicesChanged;
                if (changed || DateTime.UtcNow >= nextRead)
                {
                    devicesChanged = false;
                    bool rz = changed || DateTime.UtcNow >= nextRazer;
                    devices = demo > 0 ? Demo.Devices(demo) : Batteries.Read(rz);
                    nextRead = DateTime.UtcNow.AddSeconds(30);
                    if (rz) nextRazer = DateTime.UtcNow.AddSeconds(devices.Any(d => d.Stale && d.Percent < 0) ? 30 : 120); // niveau encore inconnu : on insiste
                    if (changed) settle = Math.Max(settle, 4);
                    if (settle > 0) { settle--; nextRead = nextRazer = DateTime.UtcNow.AddSeconds(3); } // l'appareil met quelques secondes à changer de liaison
                }
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); } // Explorateur qui redémarre, appareil débranché : on réessaie
            wake.WaitOne(2000);
        }
    }

    static Placement Locate()
    {
        var bars = new List<IntPtr>();
        foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            for (IntPtr h = IntPtr.Zero; (h = Native.FindWindowExW(IntPtr.Zero, h, cls, null)) != IntPtr.Zero; ) bars.Add(h);
        if (bars.Count == 0) return null;
        // Écran choisi, sinon un écran secondaire, sinon le principal.
        IntPtr bar = bars.OrderBy(b => { var sc = Screen.FromHandle(b); return sc.DeviceName == Config.Screen ? 0 : sc.Primary ? 2 : 1; }).First();
        Native.RECT r; Native.GetWindowRect(bar, out r);
        Func<string, Condition> id = v => new PropertyCondition(AutomationElement.AutomationIdProperty, v);
        var tasks = new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer");
        var cond = new OrCondition(id("SystemTrayIcon"), id("NotifyItemIcon"), id("StartButton"), id("SearchButton"), id("TaskViewButton"), id("WidgetsButton"), tasks);
        int left = r.L, right = r.R; bool tray = false;
        var widgets = System.Windows.Rect.Empty;
        foreach (AutomationElement e in AutomationElement.FromHandle(bar).FindAll(TreeScope.Descendants, cond))
        {
            var b = e.Current.BoundingRectangle; string name = e.Current.AutomationId;
            if (b.IsEmpty || b.Width <= 0) continue;
            if (name == "SystemTrayIcon" || name == "NotifyItemIcon") { right = Math.Min(right, (int)b.Left); tray = true; }
            else if (name == "WidgetsButton") widgets = b;
            else left = Math.Max(left, (int)b.Right);
        }
        if (!tray) right = r.R - (int)(110 * Native.GetDpiForWindow(bar) / 96f);
        // Le bouton Widgets est à gauche ou contre l'horloge selon l'alignement de la barre.
        if (!widgets.IsEmpty) { if (widgets.Left >= left && widgets.Left > (r.L + r.R) / 2) right = Math.Min(right, (int)widgets.Left); else left = Math.Max(left, (int)widgets.Right); }
        return new Placement { Taskbar = bar, Left = left - r.L, Right = right - r.L };
    }

    static string Describe(Device d) { return Config.NameOf(d) + " : " + d.Level + (d.Charging ? " (en charge)" : d.Stale ? " (en veille, dernière valeur connue)" : ""); }

    void Refresh()
    {
        var p = place;
        if (p == null || !Native.IsWindow(p.Taskbar)) return;
        if (widget == null || widgetBar != p.Taskbar || !Native.IsWindow(widget.Handle))
        {
            if (widget != null) widget.Dispose();
            widget = new Widget(p.Taskbar); widgetBar = p.Taskbar; drawn = "";
            widget.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) ShowMenu(); else if (e.Button == MouseButtons.Left) OpenSettings(); };
            string hover = null;
            widget.MouseMove += (s, e) =>
            {
                var d = widget.Zones.Where(z => z.Key.Contains(e.Location)).Select(z => z.Value).FirstOrDefault();
                string t = d != null ? Describe(d) : widget.Overflow.Count > 0 ? string.Join("\n", widget.Overflow.Select(Describe)) : "BatteryBar : clique pour régler";
                if (t != hover) tip.SetToolTip(widget, hover = t);
            };
        }
        var shown = Config.Shown(devices);
        bool light = Theme.BarLight;
        Native.RECT r; Native.GetWindowRect(p.Taskbar, out r);
        string state = p.Left + "|" + p.Right + "|" + Config.Rows + "|" + (r.B - r.T) + "|" + Native.GetDpiForWindow(p.Taskbar) + "|" + light + "|" + string.Join(";", shown.Select(d => d.Id + d.Approx + Config.IconOf(d) + Config.ColorOf(d) + d.Percent + d.Charging + d.Stale));
        if (state == drawn) return;
        widget.Draw(shown, p.Left, p.Right, light);
        drawn = state;
    }

    void OpenSettings()
    {
        if (settings == null)
        {
            settings = new Settings(() => devices, () => widget == null ? 0 : widget.Overflow.Count, () => widgetBar == IntPtr.Zero ? "" : Screen.FromHandle(widgetBar).DeviceName, () => { wake.Set(); Refresh(); });
            settings.Window.Closed += delegate { settings = null; };
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(settings.Window);
            settings.Window.Show();
        }
        if (settings.Window.WindowState == System.Windows.WindowState.Minimized) settings.Window.WindowState = System.Windows.WindowState.Normal;
        settings.Window.Activate();
    }

    void ShowMenu()
    {
        menu.Items.Clear(); menu.Renderer = new MenuLook(Theme.BarLight); menu.Font = new Font("Segoe UI", 9.5f);
        menu.Items.Add("Réglages", null, delegate { OpenSettings(); });
        var start = new ToolStripMenuItem("Lancer au démarrage de Windows") { Checked = AutoStart.On };
        start.Click += delegate { AutoStart.On = !AutoStart.On; };
        menu.Items.Add(start);
        menu.Items.Add("Quitter", null, delegate { timer.Stop(); if (widget != null) widget.Dispose(); ExitThread(); });
        foreach (ToolStripItem i in menu.Items) i.Padding = new Padding(0, 5, 0, 5);
        Theme.Dwm(menu.Handle, 33, 2); // coins arrondis
        Native.SetForegroundWindow(owner.Handle);
        menu.Show(Cursor.Position, ToolStripDropDownDirection.AboveLeft);
    }
}

static class Program
{
    static void Check(bool ok, string what) { if (!ok) throw new Exception("ECHEC : " + what); }
    static void SelfTest()
    {
        var r = Batteries.RazerRequest(0x1f, 0x80);
        Check(r.Length == 91 && r[89] == (2 ^ 7 ^ 0x80), "somme de contrôle Razer");
        Check(Batteries.RazerPercent(0xBD) == 74 && Batteries.RazerPercent(255) == 100, "pourcentage Razer");
        Check(Batteries.IconFor("Xbox Wireless Controller", new[] { "Mouse" }) == "\uE7FC", "icône manette");
        Check(Batteries.IconFor("Razer X", new[] { "Keyboard", "Mouse" }) == "\uE962", "icône souris");
        Brands.SelfTest(Check);
        Config.Parse(new[] { "screen=X", "rows=2", "order=z", "hide=a", "name=b|Mon | clavier", "icon=b|\uE765", "color=b|#107C10", "color=c|n'importe quoi" });
        var b = new Device { Id = "b", Name = "K8", Icon = "?" };
        Check(Config.NameOf(b) == "Mon | clavier" && Config.IconOf(b) == "\uE765" && Config.Hidden.Contains("a") && Config.ColorOf(b) == Color.FromArgb(16, 124, 16), "lecture des réglages");
        Check(Config.Lines().SequenceEqual(new[] { "screen=X", "rows=2", "order=z", "hide=a", "name=b|Mon | clavier", "icon=b|\uE765", "color=b|#107C10" }), "écriture des réglages");
        Config.Demo = true; Config.Hidden.Clear();
        var four = Demo.Devices(4); Func<string> seq = () => string.Join("", Config.Shown(four).Select(d => d.Id.Substring(5)));
        Config.Move(four, four[0], 2); Check(seq() == "1203", "glisser vers la droite : " + seq());
        Config.Move(four, four[3], 0); Check(seq() == "3120", "glisser au début : " + seq());
        Config.Move(four, four[3], 3); Check(seq() == "1203", "glisser à la fin : " + seq());
        four[2].Connected = false; Config.Move(four, four[3], 0); four[2].Connected = true; Check(seq() == "3120", "un appareil déconnecté garde sa place : " + seq());
        BarLayout.SelfTest(Check);
        Func<string, string, int, bool, Device> dev = (id, src, pct, asleep) => new Device { Id = id, Name = "Souris", Source = src, Percent = pct, Stale = asleep, Connected = true };
        var dongle = dev("dongle", "D", 60, true); var cable = dev("cable", "C", 72, false);
        foreach (var pair in new[] { new List<Device> { dongle, cable }, new List<Device> { cable, dongle } })
        {
            var u = Batteries.Unify(pair);
            Check(u.Count == 1 && u[0].Id == "dongle" && u[0].Percent == 72 && !u[0].Stale && u[0].Source == "C|D", "câble et dongle : un seul appareil");
            Check(dongle.Percent == 72 && cable.Id == "cable", "câble retiré : le dongle repart de la bonne valeur");
        }
        Check(Batteries.Unify(new List<Device> { dongle }).Single().Stale, "souris endormie sans câble : reste affichée");
        Check(Batteries.Unify(new List<Device> { dev("1", "R", 50, false), dev("2", "R", 60, true) }).Count == 2, "deux souris sur le même récepteur : pas de fusion");
        Check(Batteries.Unify(new List<Device> { dev("1", "A", 50, false), dev("2", "B", 60, false) }).Count == 2, "deux souris actives : pas de fusion");
        Check(Batteries.Unify(new List<Device>()).Count == 0, "aucun appareil");
        foreach (int n in new[] { 0, 1, 40 }) // la fenêtre de réglages se construit et liste tout
        {
            var fake = Demo.Devices(n); var w = new Settings(() => fake, () => 0, () => "", () => { });
            Check(w.Board.Items.Count() == n, "réglages n=" + n);
            w.CheckClickable(Check, "n=" + n);
            if (n == 40)
            {
                var first = w.Board.Items.First(); var card = ((System.Windows.Controls.Canvas)w.Window.FindName("bar")).Children.Cast<System.Windows.Controls.ContentControl>().First(c => c.Content == first);
                Func<Row, int> where = x => w.Board.Items.ToList().IndexOf(x);
                w.Board.Grab(card, new System.Windows.Point(20, 20)); w.Board.Drop(); Check(where(first) == 0, "un simple clic ne déplace rien");
                w.Board.Grab(card, new System.Windows.Point(20, 20)); w.Board.DragTo(new System.Windows.Point(136 * 3 + 20, 20)); w.Board.Drop();
                Check(where(first) == 3 * Config.Rows && Config.Shown(fake)[3 * Config.Rows] == first.D, "glisser-déposer enregistré");
                first.Shown = false; Check(w.Board.Items.Count() == 39 && !Config.Shown(fake).Contains(first.D), "masquer"); first.Shown = true;
                Check(where(first) == 3 * Config.Rows, "réafficher au même endroit");
                first.Name = "  Ma manette "; Check(Config.NameOf(first.D) == "Ma manette", "renommer"); first.Name = ""; Check(first.Name == first.D.Name, "nom vide = nom d'origine");
            }
            w.Window.Close();
        }
        foreach (int n in new[] { 0, 1, 2, 8, 40 }) foreach (int rows in new[] { 1, 2, 3 }) foreach (float dpi in new[] { 1f, 1.25f, 1.5f, 2f }) foreach (bool theme in new[] { true, false })
        {
            List<KeyValuePair<Rectangle, Device>> z;
            using (var bmp = Widget.Render(Demo.Devices(n), rows, (int)(48 * dpi), dpi, (int)(1235 * dpi), theme, out z)) Check(bmp.Width <= 1235 * dpi && bmp.Height == (int)(48 * dpi), "rendu n=" + n);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var d in Batteries.Read(true)) Console.WriteLine(d.Name + " | " + d.Percent + "% | connected=" + d.Connected + " charging=" + d.Charging + " stale=" + d.Stale);
        Console.WriteLine("OK " + sw.ElapsedMilliseconds + " ms");
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--test"))
        {
            try { SelfTest(); return 0; } catch (Exception e) { Console.WriteLine(e); return 1; }
        }
        int demo = 0, at = Array.IndexOf(args, "--demo");
        if (at >= 0)
        {
            if (at + 1 >= args.Length || !int.TryParse(args[at + 1], out demo) || demo < 1 || demo > 200) demo = 40;
            int rows; if (at + 2 < args.Length && int.TryParse(args[at + 2], out rows) && rows >= 1 && rows <= 3) Config.Rows = rows;
            Config.Demo = true;
        }
        string id = demo > 0 ? "BatteryBar.Demo" : "BatteryBar";
        bool first;
        using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, id + ".Settings"))
        using (new Mutex(true, id, out first))
        {
            if (!first) { show.Set(); return 0; } // déjà lancé : on ouvre ses réglages
            if (demo == 0) Config.Load();
            if (Config.FirstRun) { Config.Save(); show.Set(); }
            Application.EnableVisualStyles();
            Application.Run(new App(show, demo));
        }
        return 0;
    }
}
