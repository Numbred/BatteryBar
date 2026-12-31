// Lecture de batterie propre à chaque marque, pour les appareils que Windows ne sait pas lire (dongles USB).
// Uniquement des requêtes de lecture. Protocoles documentés par Solaar, HeadsetControl, rivalcfg et le noyau Linux.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

struct Reading
{
    public int Percent; public bool Charging, Approx;
    public Reading(int percent, bool charging = false, bool approx = false) { Percent = percent; Charging = charging; Approx = approx; }
    public bool Valid { get { return Percent >= 0 && Percent <= 100; } }
    public static readonly Reading None = new Reading(-1);
}

// Une interface HID ouverte en lecture/écriture, avec délai maximal.
class HidPort : IDisposable
{
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ushort[] caps);
    [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);

    public string Path; public int Vid, Pid, Page, InLen, OutLen; public bool Bluetooth;
    SafeFileHandle handle; FileStream stream;

    public string Key { get { return "VID_" + Vid.ToString("X4") + "&PID_" + Pid.ToString("X4"); } }

    public static List<HidPort> List()
    {
        var list = new List<HidPort>(); Guid g; int len;
        Native.HidD_GetHidGuid(out g);
        if (Native.CM_Get_Device_Interface_List_SizeW(out len, ref g, null, 0) != 0) return list;
        var buf = new char[len];
        if (Native.CM_Get_Device_Interface_ListW(ref g, null, buf, len, 0) != 0) return list;
        foreach (var path in new string(buf).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(path, "vid(?:_|&[0-9a-f]{4})([0-9a-f]{4})[_&]pid[_&]([0-9a-f]{4})", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var p = new HidPort { Path = path, Vid = Convert.ToInt32(m.Groups[1].Value, 16), Pid = Convert.ToInt32(m.Groups[2].Value, 16), Bluetooth = path.Contains("{0000") };
            if (!Brands.Known(p)) continue;
            using (var h = Native.CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                IntPtr d; if (h.IsInvalid || !HidD_GetPreparsedData(h, out d)) continue;
                var caps = new ushort[64]; HidP_GetCaps(d, caps); HidD_FreePreparsedData(d);
                p.Page = caps[1]; p.InLen = caps[2]; p.OutLen = caps[3];
            }
            list.Add(p);
        }
        return list;
    }

    public bool Open()
    {
        handle = Native.CreateFileW(Path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (handle.IsInvalid) return false;
        try { stream = new FileStream(handle, FileAccess.ReadWrite, 1, true); return true; }
        catch (Exception e) { if (e is IOException || e is ArgumentException || e is UnauthorizedAccessException) return false; throw; }
    }

    // data commence par le numéro de rapport (0 si l'appareil n'en utilise pas)
    public bool Write(params byte[] data)
    {
        if (data.Length > OutLen) return false;
        var full = new byte[OutLen]; data.CopyTo(full, 0);
        try
        {
            var ar = stream.BeginWrite(full, 0, full.Length, null, null);
            bool done = ar.AsyncWaitHandle.WaitOne(500);
            if (!done) CancelIoEx(handle, IntPtr.Zero);
            stream.EndWrite(ar);
            return done;
        }
        catch (IOException) { return false; }
        catch (OperationCanceledException) { return false; }
    }

    // Comme hidapi : le numéro de rapport est retiré quand il vaut 0
    public byte[] Read(int ms)
    {
        if (InLen == 0) return null;
        var buf = new byte[InLen];
        try
        {
            var ar = stream.BeginRead(buf, 0, buf.Length, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(ms)) CancelIoEx(handle, IntPtr.Zero);
            int n = stream.EndRead(ar);
            if (n == 0) return null;
            return buf[0] == 0 ? buf.Skip(1).ToArray() : buf;
        }
        catch (IOException) { return null; }
        catch (OperationCanceledException) { return null; }
    }

    public byte[] ReadUntil(Func<byte[], bool> match, int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            var r = Read((int)Math.Max(1, ms - sw.ElapsedMilliseconds));
            if (r != null && match(r)) return r;
        }
        return null;
    }

    public void Dispose() { if (stream != null) stream.Dispose(); if (handle != null) handle.Dispose(); }
}

// Un modèle = une commande + le décodage de sa réponse
class Model
{
    public string Kind; public int Vid; public int[] Pids; public byte[] Ask;
    public Func<byte[], bool> Match; public Func<byte[], Reading> Decode;
    public byte[] AskOnline; public Func<byte[], bool> Online; // facultatif : question préalable « l'appareil est-il allumé ? »
}

static class Brands
{
    const string Mouse = "\uE962", Headset = "\uE7F6", Keyboard = "\uE765", Other = "\uE83F";
    const int Logitech = 0x046D, SteelSeries = 0x1038, HyperX = 0x0951, HyperXHp = 0x03F0, Corsair = 0x1B1C, Sony = 0x054C;
    static readonly int[] DualSense = { 0x0CE6, 0x0DF2 }, DualShock = { 0x05C4, 0x09CC, 0x0BA0 };

    static int Steps(byte v, int max) { return Math.Min(100, v * 100 / max); }

    public static readonly Model[] Models = {
        // --- SteelSeries, casques
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x12B3, 0x12B6, 0x12D7, 0x12D5 }, Ask = new byte[] { 6, 0x12 },
            Match = r => r[0] == 6 && r[1] == 0x12, Decode = r => r[2] == 1 ? Reading.None : new Reading(r[3]) },
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x1260, 0x12AD, 0x1252, 0x1280 }, Ask = new byte[] { 6, 0x18 },
            Match = r => r[0] == 6 && r[1] == 0x18, Decode = r => r[2] == 0 ? Reading.None : new Reading(r[2]) },
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x12C2, 0x12C4 }, Ask = new byte[] { 0, 0x20 },
            Match = r => r.Length > 4, Decode = r => r[3] < 0x64 ? Reading.None : new Reading(Steps((byte)(r[3] - 0x64), 0x9A - 0x64), r[4] == 1) },
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x1290 }, Ask = new byte[] { 0x40, 0xAA }, AskOnline = new byte[] { 0x41, 0xAA }, Online = r => r[0] != 2,
            Match = r => r[0] <= 4, Decode = r => new Reading(Steps(r[0], 4), false, true) },
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x220E, 0x2212, 0x2216, 0x2236 }, Ask = new byte[] { 0, 0xB0 },
            Match = r => r[0] == 0xB0, Decode = r => r[1] == 1 ? Reading.None : new Reading(Steps(r[2], 4), r[3] == 1, true) },
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x2269, 0x226D, 0x2232, 0x2253 }, Ask = new byte[] { 0, 0xB0 },
            Match = r => r[0] == 0xB0, Decode = r => r[1] == 2 ? Reading.None : new Reading(r[3], r[4] == 1) },
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x2202, 0x2206, 0x220A, 0x223A, 0x227A, 0x22A4 }, Ask = new byte[] { 0, 0xB0 },
            Match = r => r[0] == 0xB0, Decode = r => r[3] == 0 ? Reading.None : new Reading(Steps(r[2], 4), r[3] <= 2, true) },
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x22A1, 0x227E, 0x2258, 0x229E, 0x22AD, 0x22A9, 0x22A5, 0x22A7 }, Ask = new byte[] { 0, 0xB0 },
            Match = r => r[0] == 0xB0, Decode = r => r[3] == 0 ? Reading.None : new Reading(r[2], r[3] <= 2) },
        new Model { Kind = Headset, Vid = SteelSeries, Pids = new[] { 0x12E0, 0x12E5 }, Ask = new byte[] { 6, 0xB0 },
            Match = r => r[0] == 6 && r[1] == 0xB0 && r.Length > 15, Decode = r => r[15] == 1 ? Reading.None : new Reading(Steps(r[6], 8), r[15] == 2, true) },
        // --- SteelSeries, souris (Aerox, Prime : 0x40 = mode sans fil ; Rival 3 et 650)
        new Model { Kind = Mouse, Vid = SteelSeries, Pids = new[] { 0x1838, 0x1878, 0x1852, 0x185C, 0x1860, 0x1858, 0x1874, 0x1840, 0x1848 }, Ask = new byte[] { 0, 0xD2 }, Match = r => (r[0] & 0xBF) == 0x92, Decode = Aerox },
        new Model { Kind = Mouse, Vid = SteelSeries, Pids = new[] { 0x183A, 0x187A, 0x1854, 0x185E, 0x1862, 0x185A, 0x1876, 0x1842, 0x184A }, Ask = new byte[] { 0, 0x92 }, Match = r => (r[0] & 0xBF) == 0x92, Decode = Aerox },
        new Model { Kind = Mouse, Vid = SteelSeries, Pids = new[] { 0x1830, 0x1872, 0x1726, 0x172B }, Ask = new byte[] { 0, 0xAA, 1 },
            Match = r => r[0] > 0 && r[0] <= 100, Decode = r => new Reading(r[0], r[2] != 0) },
        // --- HyperX, casques
        new Model { Kind = Headset, Vid = HyperX, Pids = new[] { 0x16C4, 0x1723 }, Ask = new byte[] { 0x21, 0xFF, 5 },
            Match = r => r[0] == 0x21 && r[1] == 0xFF && r[2] == 5, Decode = r => CloudFlight(r[3] << 8 | r[4]) },
        new Model { Kind = Headset, Vid = HyperX, Pids = new[] { 0x1718 }, Ask = new byte[] { 6, 0, 2, 0, 0x9A, 0, 0, 0x68, 0x4A, 0x8E, 0x0A, 0, 0, 0, 0xBB, 2 },
            Match = r => r[0] == 0x0B && r[2] == 0xBB && r[3] == 2, Decode = r => r[7] == 0 ? Reading.None : new Reading(r[7]) },
        new Model { Kind = Headset, Vid = HyperXHp, Pids = new[] { 0x0696, 0x018B }, Ask = new byte[] { 6, 0xFF, 0xBB, 2 },
            Match = r => r[0] == 6 && r[1] == 0xFF && r[2] == 0xBB && r[3] == 2, Decode = r => r[7] == 0 ? Reading.None : new Reading(r[7]) },
        new Model { Kind = Headset, Vid = HyperXHp, Pids = new[] { 0x098D }, Ask = new byte[] { 0x21, 0xBB, 0x0B }, AskOnline = new byte[] { 0x21, 0xBB, 3 }, Online = r => r[3] != 1,
            Match = r => r[0] == 0x21 && r[1] == 0xBB && r[2] == 0x0B, Decode = r => r[3] == 0 ? Reading.None : new Reading(r[3]) },
        // --- Corsair Void et HS70 (bit 7 = position du micro)
        new Model { Kind = Headset, Vid = Corsair, Pids = new[] { 0x1B1C, 0x1B27, 0x0A14, 0x0A16, 0x0A17, 0x0A1D, 0x0A1A, 0x1B2A, 0x1B23, 0x1B29, 0x0A55, 0x0A51, 0x0A52, 0x0A38, 0x0A4F, 0x0A2B, 0x0A75, 0x0A56 },
            Ask = new byte[] { 0xC9, 0x64 }, Match = r => r[0] == 0x64, Decode = r => r[4] == 0 ? Reading.None : new Reading(r[2] & 0x7F, r[4] == 4 || r[4] == 5) },
    };

    static Reading Aerox(byte[] r) { return new Reading(((r[1] & 0x7F) - 1) * 5, (r[1] & 0x80) != 0); }
    static Reading CloudFlight(int mv)
    {
        if (mv > 0x100B || mv <= 3000) return Reading.None; // en charge, la tension ne dit rien du niveau
        if (mv <= 3648) return new Reading((int)(0.00125 * mv), false, true);
        if (mv > 3975) return new Reading(100, false, true);
        double v = mv;
        return new Reading(Math.Max(0, Math.Min(100, (int)Math.Round(0.00000002547505 * v * v * v * v - 0.0003900299 * v * v * v + 2.238321 * v * v - 5706.256 * v + 5452299.0))), false, true);
    }

    static Model Find(HidPort p) { return Models.FirstOrDefault(m => m.Vid == p.Vid && m.Pids.Contains(p.Pid)); }
    public static bool Known(HidPort p)
    {
        if (p.Vid == Sony) return DualSense.Contains(p.Pid) || DualShock.Contains(p.Pid);
        return !p.Bluetooth && (p.Vid == Logitech || Find(p) != null); // en Bluetooth, Windows donne déjà le niveau
    }

    static Reading Query(Model m, HidPort p)
    {
        if (m.AskOnline != null)
        {
            if (!p.Write(m.AskOnline)) return Reading.None;
            var on = p.Read(500);
            if (on == null || !m.Online(on)) return Reading.None;
        }
        if (!p.Write(m.Ask)) return Reading.None;
        var r = p.ReadUntil(x => x.Length > 4 && m.Match(x), 600);
        return r == null ? Reading.None : m.Decode(r);
    }

    // ---------- Logitech HID++ 2.0 : souris, claviers et casques, sur récepteur Unifying, Bolt ou Lightspeed

    public class HidPP
    {
        const byte Soft = 0x0B; // identifie nos requêtes parmi celles de G HUB
        readonly Func<byte[], byte[]> send; readonly byte index;
        public HidPP(Func<byte[], byte[]> send, byte index) { this.send = send; this.index = index; }

        // Renvoie les octets utiles de la réponse, ou null
        byte[] Call(byte feature, int function, params byte[] args)
        {
            var q = new byte[20]; q[0] = 0x11; q[1] = index; q[2] = feature; q[3] = (byte)(function << 4 | Soft);
            args.CopyTo(q, 4);
            var r = send(q);
            return r == null || r[2] != feature || r[3] != q[3] ? null : r.Skip(4).ToArray();
        }
        // 0 = absente, -1 = pas de réponse
        int Feature(int id) { var r = Call(0, 0, (byte)(id >> 8), (byte)id); return r == null ? -1 : r[0]; }

        public Reading Battery()
        {
            int f = Feature(0x1004);
            if (f < 0) return Reading.None; // personne à cet emplacement, ou appareil endormi
            byte[] r;
            if (f > 0 && (r = Call((byte)f, 1)) != null)
            {
                bool charging = r[2] == 1 || r[2] == 2 || r[2] == 4;
                if (r[0] > 0) return new Reading(r[0], charging);
                return new Reading(r[1] >= 8 ? 90 : r[1] >= 4 ? 50 : r[1] >= 2 ? 20 : 5, charging, true);
            }
            if ((f = Feature(0x1000)) > 0 && (r = Call((byte)f, 0)) != null && r[0] > 0) return new Reading(r[0], r[2] == 1 || r[2] == 2 || r[2] == 4);
            if ((f = Feature(0x1001)) > 0 && (r = Call((byte)f, 0)) != null) return new Reading(FromVoltage(r[0] << 8 | r[1]), (r[2] & 0x80) != 0, true);
            if ((f = Feature(0x1F20)) > 0 && (r = Call((byte)f, 0)) != null && (r[2] & 1) != 0) return new Reading(FromVoltage(r[0] << 8 | r[1]), (r[2] & 2) != 0, true);
            return Reading.None;
        }

        public void Identify(out string name, out string icon)
        {
            name = ""; icon = Other;
            int f = Feature(5); if (f <= 0) return;
            var r = Call((byte)f, 0); if (r == null) return;
            int len = Math.Min((int)r[0], 48);
            while (name.Length < len)
            {
                r = Call((byte)f, 1, (byte)name.Length); if (r == null) break;
                name += Encoding.ASCII.GetString(r, 0, Math.Min(16, len - name.Length));
            }
            name = name.TrimEnd('\0', ' ');
            r = Call((byte)f, 2); if (r == null) return;
            icon = r[0] == 0 || r[0] == 2 ? Keyboard : r[0] == 3 || r[0] == 4 || r[0] == 5 ? Mouse : r[0] == 8 ? Headset : Other;
        }
    }

    // Courbe de décharge d'une batterie Li-ion (Solaar)
    static readonly int[,] Curve = { { 4186, 100 }, { 4067, 90 }, { 3989, 80 }, { 3922, 70 }, { 3859, 60 }, { 3811, 50 }, { 3778, 40 }, { 3751, 30 }, { 3717, 20 }, { 3671, 10 }, { 3646, 5 }, { 3579, 2 }, { 3500, 0 } };
    public static int FromVoltage(int mv)
    {
        if (mv < 2500 || mv > 5000) return -1;
        if (mv >= Curve[0, 0]) return 100;
        for (int i = 1; i < Curve.GetLength(0); i++)
            if (mv >= Curve[i, 0]) return Curve[i, 1] + (Curve[i - 1, 1] - Curve[i, 1]) * (mv - Curve[i, 0]) / (Curve[i - 1, 0] - Curve[i, 0]);
        return 0;
    }

    static IEnumerable<Device> FromLogitech(HidPort p)
    {
        Func<byte[], byte[]> send = q =>
        {
            if (!p.Write(q)) return null;
            return p.ReadUntil(r => r.Length >= 7 && r[1] == q[1] && ((r[2] == q[2] && r[3] == q[3]) || ((r[2] == 0xFF || r[2] == 0x8F) && r[3] == q[2] && r[4] == q[3])), 350);
        };
        bool receiver = p.Pid >> 8 == 0xC5; // un récepteur dessert jusqu'à 6 appareils
        foreach (byte i in receiver ? new byte[] { 1, 2, 3, 4, 5, 6 } : new byte[] { 0xFF })
        {
            var pp = new HidPP(send, i); var b = pp.Battery();
            if (!b.Valid) continue;
            string name, icon; pp.Identify(out name, out icon);
            yield return Make(p, "logitech-" + p.Pid.ToString("X4") + "-" + i, name == "" ? "" : "Logitech " + name, icon, b);
        }
    }

    // ---------- PlayStation : le niveau est dans les rapports d'entrée. On n'active pas le mode étendu Bluetooth : il gêne certains jeux.
    public static Reading PlayStation(byte[] r, bool dualSense, bool bluetooth, bool dongle)
    {
        if (dualSense)
        {
            int at = bluetooth ? 54 : 53;
            if (r[0] != (bluetooth ? 0x31 : 0x01) || r.Length <= at) return Reading.None;
            int state = r[at] >> 4;
            if (state > 2) return Reading.None;
            return new Reading(state == 2 ? 100 : Math.Min(100, (r[at] & 15) * 10 + 5), state == 1);
        }
        int k = bluetooth ? 32 : 30;
        if (r[0] != (bluetooth ? 0x11 : 0x01) || r.Length <= k + 1 || (dongle && (r[k + 1] & 4) != 0)) return Reading.None;
        bool cable = (r[k] & 16) != 0; int c = r[k] & 15;
        if (cable && c > 11) return Reading.None;
        return new Reading(c >= (cable ? 11 : 10) ? 100 : Math.Min(100, c * 10 + 5), cable && c < 11);
    }

    // ---------- Manettes Xbox sur dongle : Windows ne donne que 4 paliers
    [StructLayout(LayoutKind.Sequential)] struct XCaps { public long A, B; public int C; public ushort Vid, Pid, Version, U1; public uint U2; }
    [DllImport("xinput1_4.dll")] static extern int XInputGetBatteryInformation(int user, byte type, out ushort info);
    [DllImport("xinput1_4.dll", EntryPoint = "#108")] static extern int XInputGetCapabilitiesEx(int one, int user, int flags, out XCaps caps);
    public static Reading XInput(ushort info)
    {
        int type = info & 0xFF, level = info >> 8;
        return (type != 2 && type != 3) || level > 3 ? Reading.None : new Reading(new[] { 5, 25, 60, 100 }[level], false, true);
    }
    public static IEnumerable<Device> FromXInput(Func<int, int, bool> knownBluetooth)
    {
        for (int i = 0; i < 4; i++)
        {
            ushort info; XCaps caps;
            if (XInputGetBatteryInformation(i, 0, out info) != 0) continue;
            var b = XInput(info);
            if (!b.Valid || (XInputGetCapabilitiesEx(1, i, 0, out caps) == 0 && knownBluetooth(caps.Vid, caps.Pid))) continue; // déjà lue, et mieux, par Windows
            yield return new Device { Id = "xinput-" + i, Name = "Manette Xbox " + (i + 1), Percent = b.Percent, Approx = true, Connected = true, Icon = Batteries.Pad, Seen = DateTime.UtcNow };
        }
    }

    static Device Make(HidPort p, string id, string name, string icon, Reading b)
    {
        return new Device { Id = id, Name = name, Icon = icon, Percent = b.Percent, Charging = b.Charging, Approx = b.Approx, Connected = true, Source = p.Key, Seen = DateTime.UtcNow };
    }

    // nameOf : nom du produit d'après Windows, pour une clé VID/PID
    public static List<Device> Read(List<Device> previous, Func<string, string> nameOf)
    {
        var found = new List<Device>(); var ports = HidPort.List();
        foreach (var p in ports)
            using (p)
            {
                bool sony = p.Vid == Sony, logi = p.Vid == Logitech;
                if (logi ? p.OutLen != 20 || p.Page < 0xFF00 : !sony && (p.Page < 0xFF00 || p.OutLen == 0)) continue;
                if (sony && p.InLen < 64) continue;
                string id = p.Key + (sony && p.Bluetooth ? p.Path.GetHashCode().ToString("X") : "");
                if (!logi && found.Any(d => d.Id == id)) continue;
                if (!p.Open()) continue;
                if (logi) { foreach (var d in FromLogitech(p)) if (found.All(x => x.Id != d.Id)) found.Add(d); continue; }
                Reading b; string icon;
                if (sony)
                {
                    var r = p.Read(300); bool ds = DualSense.Contains(p.Pid); icon = Batteries.Pad;
                    b = r == null ? Reading.None : PlayStation(r, ds, p.Bluetooth, p.Pid == 0x0BA0);
                }
                else { var m = Find(p); b = Query(m, p); icon = m.Kind; }
                if (b.Valid) found.Add(Make(p, id, sony ? (DualSense.Contains(p.Pid) ? "DualSense" : "DualShock 4") : "", icon, b));
            }
        foreach (var d in found.Where(d => d.Name == "")) d.Name = nameOf(d.Source);
        // Dongle présent mais appareil muet : il dort. On garde la dernière valeur, grisée, 30 minutes.
        foreach (var o in previous.Where(o => found.All(d => d.Id != o.Id) && DateTime.UtcNow - o.Seen < TimeSpan.FromMinutes(30) && ports.Any(p => p.Key == o.Source)))
            found.Add(new Device { Id = o.Id, Name = o.Name, Icon = o.Icon, Percent = o.Percent, Approx = o.Approx, Connected = true, Stale = true, Source = o.Source, Seen = o.Seen });
        return found;
    }

    // Appareils simulés : vérifie le décodage sans posséder le matériel
    public static void SelfTest(Action<bool, string> check)
    {
        // Souris sur récepteur : fonction 0x1004 à l'index 7, nom à l'index 3
        Func<byte[], byte[]> mouse = q =>
        {
            var r = new byte[20]; Array.Copy(q, r, 4); int fn = q[3] >> 4;
            if (q[1] != 2) return null;
            if (q[2] == 0) { int id = q[4] << 8 | q[5]; r[4] = (byte)(id == 0x1004 ? 7 : id == 5 ? 3 : 0); }
            else if (q[2] == 7 && fn == 1) { r[4] = 64; r[5] = 4; r[6] = 1; }
            else if (q[2] == 3 && fn == 0) r[4] = 20;
            else if (q[2] == 3 && fn == 1) Encoding.ASCII.GetBytes("PRO X SUPERLIGHT 2XX".Substring(q[4], Math.Min(16, 20 - q[4]))).CopyTo(r, 4);
            else if (q[2] == 3 && fn == 2) r[4] = 3;
            return r;
        };
        var pp = new HidPP(mouse, 2); var b = pp.Battery(); string name, icon; pp.Identify(out name, out icon);
        check(b.Percent == 64 && b.Charging && name == "PRO X SUPERLIGHT 2XX" && icon == Mouse, "Logitech, batterie unifiée");
        check(!new HidPP(mouse, 1).Battery().Valid, "Logitech, emplacement vide");
        Func<byte[], byte[]> headset = q =>
        {
            var r = new byte[20]; Array.Copy(q, r, 4);
            if (q[2] == 0) r[4] = (byte)((q[4] << 8 | q[5]) == 0x1F20 ? 6 : 0); else { r[4] = 3859 >> 8; r[5] = 3859 & 0xFF; r[6] = 1; }
            return r;
        };
        b = new HidPP(headset, 0xFF).Battery();
        check(b.Percent == 60 && b.Approx && !b.Charging, "Logitech, casque par tension");
        check(FromVoltage(4300) == 100 && FromVoltage(3400) == 0 && FromVoltage(0) == -1, "courbe de tension");

        Func<int, byte[], Reading> model = (pid, r) => { var m = Models.Single(x => x.Pids.Contains(pid)); Array.Resize(ref r, 64); return m.Match(r) ? m.Decode(r) : Reading.None; };
        check(model(0x1838, new byte[] { 0xD2, 0x80 | 16 }).Percent == 75 && model(0x1838, new byte[] { 0xD2, 0x80 | 16 }).Charging, "Aerox");
        check(!model(0x1838, new byte[] { 0xD2, 0 }).Valid, "Aerox éteinte");
        check(model(0x2202, new byte[] { 0xB0, 0, 3, 3 }).Percent == 75 && !model(0x2202, new byte[] { 0xB0, 0, 3, 0 }).Valid, "Arctis Nova 7");
        check(model(0x2232, new byte[] { 0xB0, 0, 0, 88, 1 }).Charging, "Arctis Nova 5");
        check(model(0x0696, new byte[] { 6, 0xFF, 0xBB, 2, 0, 0, 0, 42 }).Percent == 42, "HyperX Cloud II");
        check(model(0x0A14, new byte[] { 0x64, 0, 0x80 | 50, 0, 1 }).Percent == 50, "Corsair Void, micro levé");
        check(CloudFlight(3900).Valid && !CloudFlight(4200).Valid, "Cloud Flight");
        check(Models.SelectMany(m => m.Pids.Select(p => m.Vid << 16 | p)).GroupBy(x => x).All(g => g.Count() == 1), "modèle en double");

        var ds = new byte[64]; ds[0] = 1; ds[53] = 0x17;
        check(PlayStation(ds, true, false, false).Percent == 75 && PlayStation(ds, true, false, false).Charging, "DualSense USB");
        check(!PlayStation(new byte[78], true, true, false).Valid, "DualSense Bluetooth, mode simple");
        check(XInput(0x0202).Percent == 60 && !XInput(0x0301).Valid, "Xbox sur dongle, et filaire");
    }
}
