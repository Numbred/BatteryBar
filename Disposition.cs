// Placement des appareils dans la barre (lignes, ordre, débordement), et mode démo.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

static class BarLayout
{
    // Remplit de haut en bas puis de gauche à droite. Renvoie les cases des appareils visibles ;
    // s'il manque de la place, la dernière case est réservée à « +N » et shown < widths.Count.
    public static List<Rectangle> Compute(IList<int> widths, int rows, int height, int available, int moreWidth, out int shown)
    {
        int n = widths.Count; rows = Math.Max(1, Math.Min(rows, n));
        for (int cols = (n + rows - 1) / rows; ; cols--)
        {
            int cells = cols * rows; bool cut = cells < n;
            shown = cut ? cells - 1 : n;
            int count = cut ? cells : n;
            var colWidth = new int[cols];
            for (int i = 0; i < count; i++) colWidth[i / rows] = Math.Max(colWidth[i / rows], cut && i == count - 1 ? moreWidth : widths[i]);
            if (cols > 1 && colWidth.Sum() > available) continue;
            var result = new List<Rectangle>();
            for (int i = 0; i < count; i++)
            {
                int c = i / rows, r = i % rows, top = height * r / rows;
                result.Add(new Rectangle(colWidth.Take(c).Sum(), top, colWidth[c], height * (r + 1) / rows - top));
            }
            return result;
        }
    }

    public static void SelfTest(Action<bool, string> check)
    {
        var rnd = new Random(1); int cases = 0;
        foreach (int n in new[] { 1, 2, 3, 5, 7, 8, 13, 40, 41, 100 })
            foreach (int rows in new[] { 1, 2, 3 })
                foreach (int height in new[] { 40, 48, 60, 72, 96 })
                    foreach (int available in new[] { 0, 60, 200, 640, 1243, 5000 })
                    {
                        var w = Enumerable.Range(0, n).Select(i => rnd.Next(50, 90)).ToList(); int shown;
                        var r = Compute(w, rows, height, available, 40, out shown); string id = " n=" + n + " lignes=" + rows + " h=" + height + " place=" + available;
                        check(r.Count == (shown < n ? shown + 1 : n), "nombre de cases" + id);
                        check(r.Max(x => x.Right) <= Math.Max(available, 90), "débordement" + id);
                        check(r.All(x => x.Top >= 0 && x.Bottom <= height && x.Width > 0), "hors de la barre" + id);
                        for (int i = 0; i < r.Count; i++)
                        {
                            check(i >= shown || r[i].Width >= w[i], "texte coupé" + id);
                            for (int j = i + 1; j < r.Count; j++) check(!r[i].IntersectsWith(r[j]), "chevauchement" + id);
                        }
                        if (available == 5000 && n <= 40) check(shown == n, "tout doit tenir" + id);
                        cases++;
                    }
        Console.WriteLine(cases + " dispositions vérifiées");
    }
}

// BatteryBar.exe --demo 40 : appareils fictifs, pour voir la place prise. Rien n'est enregistré.
static class Demo
{
    public static List<Device> Devices(int n)
    {
        var kinds = new[] { "Manette", "Souris", "Clavier", "Casque", "Enceinte", "Téléphone", "Stylet" };
        return Enumerable.Range(0, n).Select(i =>
        {
            string kind = kinds[i % kinds.Length]; int k = 0;
            while (Batteries.Icons[k, 0] != kind) k++;
            return new Device
            {
                Id = "demo-" + i, Name = kind + " " + (i / kinds.Length + 1), Icon = Batteries.Icons[k, 1], Percent = i % 11 == 0 ? 100 : (i * 37 + 8) % 101,
                Connected = true, Charging = i % 9 == 4, Stale = i % 13 == 6, Approx = i % 10 == 3
            };
        }).ToList();
    }
}
