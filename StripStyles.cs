using System;
using System.Collections.Generic;
using System.Linq;

// Built-in animations of the MELK RGBIC controllers, numbered as in the Magic Lantern "Style" tab.
// Codes and names from lotus-lamp-rs, MIT, Copyright (c) 2026 bombpersons.
public enum Motion { Auto, Magic, Energy, Jump, Strobe, Gradual, Marquee, Race, Wave, Flush, FlushClose, FlushOpen,
    Close, Open, Transition, Water, Flow, Tail, Running, Dot }

public sealed record StripStyle(byte Id, string Name, string Group, int Number, Motion Motion, string Colors, bool Back = false);

public static class StripStyles
{
    const string Seven = "RYGCBPW";
    static readonly List<StripStyle> all = new();
    public static IReadOnlyList<StripStyle> All => all;
    public static readonly string[] Groups;
    public static StripStyle Find(int id) => all.Find(style => style.Id == id);

    static string Label(string colors) => colors.Length > 1 ? string.Join("-", colors.ToCharArray()) : colors switch {
        "7" => "7-Color", "R" => "Red", "G" => "Green", "B" => "Blue", "Y" => "Yellow", "C" => "Cyan", "P" => "Purple", _ => "White" };

    static void Add(string group, int id, string name, Motion motion, string colors, bool back = false) =>
        all.Add(new((byte)id, name, group, all.Count(style => style.Group == group) + 1, motion, colors.Replace("7", Seven), back));

    static void Singles(string group, int first, string suffix, Motion motion, params string[] colors)
    {
        foreach (var c in colors) Add(group, first++, $"{Label(c)} {suffix}", motion, c);
    }

    // The controller stores each moving pattern next to the same one in the other direction.
    static void Pairs(string group, int first, string suffix, Motion motion, params string[] colors)
    {
        foreach (var c in colors) {
            Add(group, first++, $"{Label(c)} {suffix}", motion, c);
            Add(group, first++, $"{Label(c)} {suffix} Back", motion, c, true);
        }
    }

    static void CloseOpen(string group, int first, string prefix, Motion close, Motion open, params string[] colors)
    {
        foreach (var c in colors) {
            Add(group, first++, $"{Label(c)} {prefix}Close", close, c);
            Add(group, first++, $"{Label(c)} {prefix}Open", open, c);
        }
    }

    static void RunningGroup(string group, string suffix, bool back)
    {
        int id = back ? 0x5a : 0x59;
        foreach (var c in new[] { "R", "G", "B", "Y", "C", "P", "W", "7", "RGB", "YCP", "BPCY", "BGCY" }) {
            Add(group, id, $"{Label(c)} {suffix}", Motion.Running, c, back);
            id += 2;
        }
        // Background first, then the colors of the moving dot.
        foreach (var c in new[] { "WR", "RG", "GB", "BY", "YC", "CP", "PW", "RW", "R7", "G7", "B7", "Y7", "C7", "P7", "W7" }) {
            AddDot(c);
            id += 2;
        }
        id = back ? 0xa8 : 0xa7;
        foreach (var c in new[] { "BG", "RG", "BR", "YC", "PY", "YW", "WY" }) {
            AddDot(c);
            id += 2;
        }
        void AddDot(string c) => Add(group, id,
            $"{Label(c[1..])}{(c[1] == '7' ? "" : "-Dot")} in {Label(c[..1])} {suffix}", Motion.Dot, c, back);
    }

    static StripStyles()
    {
        const string basic = "Básico", openClose = "Abre e fecha", transition = "Transição", water = "Água",
            flow = "Fluxo", tail = "Cauda", running = "Corrida", runBack = "Corrida inversa";
        string[] mixes = { "7", "RGB", "YCP" };
        Add(basic, 0x00, "Auto Play", Motion.Auto, "7");
        Add(basic, 0x01, "Magic Forward", Motion.Magic, "RYGCBP");
        Add(basic, 0x02, "Magic Back", Motion.Magic, "RYGCBP", true);
        Add(basic, 0xd4, "7-Color Energy", Motion.Energy, "7");
        Singles(basic, 0xc1, "Jump", Motion.Jump, mixes);
        Singles(basic, 0xc4, "Strobe", Motion.Strobe, mixes);
        Singles(basic, 0xc7, "Gradual", Motion.Gradual, "7", "RY", "RP", "GC", "GY", "BP");
        Singles(basic, 0xcd, "Marquee", Motion.Marquee, "R", "G", "B", "Y", "C", "P", "W");
        Pairs(basic, 0x4d, "Race", Motion.Race, mixes);
        Pairs(basic, 0x53, "Wave", Motion.Wave, mixes);
        Pairs(basic, 0xb5, "Flush", Motion.Flush, mixes);
        CloseOpen(basic, 0xbb, "Flush ", Motion.FlushClose, Motion.FlushOpen, mixes);
        CloseOpen(openClose, 0x39, "", Motion.Close, Motion.Open, "7", "RGB", "YCP", "R", "G", "B", "Y", "C", "P", "W");
        Pairs(transition, 0x03, "Trans", Motion.Transition, mixes);
        int id = 0x09;
        foreach (char target in "RGBCYPW") {
            string name = $"6-Color to {Label(target.ToString())}";
            string colors = string.Concat(Seven.Where(c => c != target).Select(c => $"{c}{target}"));
            Add(transition, id++, name, Motion.Transition, colors);
            Add(transition, id++, name + " Back", Motion.Transition, colors, true);
        }
        Pairs(water, 0x27, "Water", Motion.Water, "7", "RGB", "YCP", "RG", "GB", "YB", "YC", "CP", "W");
        Pairs(flow, 0x8f, "Flow", Motion.Flow, "WRW", "WGW", "WBW", "WYW", "WCW", "WPW", "RWR", "GWG", "BWB", "YWY", "CWC", "PWP");
        Pairs(tail, 0x17, "Tail", Motion.Tail, "7", "R", "G", "B", "Y", "C", "P", "W");
        RunningGroup(running, "Running", false);
        RunningGroup(runBack, "Run Back", true);
        Groups = all.Select(style => style.Group).Distinct().ToArray();
        tour = all.Where(style => style.Group == basic && style.Motion is not (Motion.Auto or Motion.Strobe)).ToArray();
    }

    static readonly StripStyle[] tour;

    // Beats per second. The top speed keeps the strobe preview below three flashes per second.
    public static double Rate(double speed) => .3 + speed / 100 * 2.4;

    // Approximates the controller animation. position goes from 0 to 1 along the strip, time is in beats.
    public static (double R, double G, double B) Sample(StripStyle style, double position, double time)
    {
        if (style.Motion == Motion.Auto) {
            const int beats = 6;
            return Sample(tour[(int)(Math.Floor(time / beats) % tour.Length)], position, time);
        }
        double p = style.Back ? 1 - position : position;
        double beat = Math.Floor(time), progress = time - beat;
        double x = p * 3 - time, cell = Math.Floor(x), inside = x - cell;
        double fromEnds = 1 - Math.Abs(2 * p - 1);
        string colors = style.Colors;
        var black = (0d, 0d, 0d);
        switch (style.Motion) {
            case Motion.Magic: return Blend(colors, p * 6 - time * 2);
            case Motion.Energy: return Scale(Blend(colors, p * 5 - time), .3 + .7 * Pulse(p * 2 - time * 1.5));
            case Motion.Jump: return At(colors, beat);
            case Motion.Strobe: return progress < .5 ? At(colors, beat) : black;
            case Motion.Gradual: return Blend(colors, time * .6);
            case Motion.Marquee: x = p * 9 - time * 2; return x - Math.Floor(x) < .4 ? At(colors, 0) : black;
            case Motion.Race: return inside < .7 ? At(colors, cell) : black;
            case Motion.Wave: return Scale(At(colors, cell), .12 + .88 * Pulse(x));
            case Motion.Flush: return At(colors, p < progress ? beat : beat - 1);
            case Motion.FlushClose: return At(colors, fromEnds < progress ? beat : beat - 1);
            case Motion.FlushOpen: return At(colors, 1 - fromEnds < progress ? beat : beat - 1);
            case Motion.Close: return fromEnds < progress * 1.25 ? At(colors, beat) : black;
            case Motion.Open: return 1 - fromEnds < progress * 1.25 ? At(colors, beat) : black;
            case Motion.Transition: return Blend(colors, x);
            case Motion.Water: return Scale(At(colors, cell), inside * inside);
            case Motion.Flow: return Mix(At(colors, 0), At(colors, 1), Pulse(p * 2 - time));
            case Motion.Tail:
                double lap = Math.Floor(time * .5), behind = (time * .5 - lap) * 1.5 - p;
                return behind is >= 0 and < .5 ? Scale(At(colors, lap), Math.Pow(1 - behind * 2, 2)) : black;
            case Motion.Running: x = p * 2 - time; return x - Math.Floor(x) >= .5 ? At(colors, Math.Floor(x)) : black;
            default: return inside < .22 ? At(colors[1..], cell) : At(colors, 0);
        }
    }

    static double Pulse(double x) => Math.Pow(Math.Sin(Math.PI * x), 2);

    static (double R, double G, double B) At(string colors, double index)
    {
        int count = colors.Length;
        return colors[(int)((index % count + count) % count)] switch {
            'R' => (1, 0, 0), 'G' => (0, 1, 0), 'B' => (0, 0, 1), 'Y' => (1, 1, 0), 'C' => (0, 1, 1), 'P' => (1, 0, 1), _ => (1, 1, 1) };
    }

    static (double R, double G, double B) Blend(string colors, double x) =>
        Mix(At(colors, Math.Floor(x)), At(colors, Math.Floor(x) + 1), x - Math.Floor(x));

    static (double R, double G, double B) Mix((double R, double G, double B) a, (double R, double G, double B) b, double amount) =>
        (a.R + (b.R - a.R) * amount, a.G + (b.G - a.G) * amount, a.B + (b.B - a.B) * amount);

    static (double R, double G, double B) Scale((double R, double G, double B) color, double by) =>
        (color.R * by, color.G * by, color.B * by);
}
