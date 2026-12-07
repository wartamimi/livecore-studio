using System.Globalization;

namespace LiveCore.Core;

/// <summary>
/// Show commands, one per line (# starts a comment). N = input number, O = overlay number (as shown in the app):
/// preview N · program N · cut · auto · transition dissolve|dip|wipe [ms] · ftb on|off|toggle ·
/// overlay O on|off|toggle · mute N · unmute N · volume N dB · wait ms · stream start|stop · record start|stop
/// </summary>
public static class Macro
{
    public sealed record Step(int Line, string Command, string[] Args);

    static readonly Dictionary<string, int> Arity = new()
    {
        ["preview"] = 1, ["program"] = 1, ["cut"] = 0, ["auto"] = 0, ["transition"] = -1, ["ftb"] = 1, ["overlay"] = 2,
        ["mute"] = 1, ["unmute"] = 1, ["volume"] = 2, ["wait"] = 1, ["stream"] = 1, ["record"] = 1,
    };

    /// <summary>All macros as editable text: "[Name] Hotkey" header lines, each followed by its commands.</summary>
    public static string Format(IEnumerable<MacroSpec> macros) =>
        string.Join("\n\n", macros.Select(m => $"[{m.Name}] {m.Hotkey}".TrimEnd() + "\n" + m.Script.Trim()));

    /// <summary>Reads text written by <see cref="Format"/>; every script is checked with <see cref="Parse"/>.</summary>
    public static List<MacroSpec> ParseAll(string text)
    {
        var macros = new List<MacroSpec>();
        foreach (var block in ("\n" + text.Replace("\r", "")).Split("\n[").Skip(1))
        {
            var end = block.IndexOf(']');
            if (end < 0) throw new FormatException($"Macro \"[{block.Split('\n')[0]}\" needs a closing ].");
            var lines = block[(end + 1)..].Split('\n', 2);
            var script = lines.Length > 1 ? lines[1].Trim() : "";
            try { Parse(script); }
            catch (FormatException e) { throw new FormatException($"Macro {block[..end]}: {e.Message}"); }
            macros.Add(new MacroSpec(block[..end].Trim(), lines[0].Trim(), script));
        }
        return macros;
    }

    /// <summary>Parses a script; throws <see cref="FormatException"/> naming the bad line.</summary>
    public static IReadOnlyList<Step> Parse(string script)
    {
        var steps = new List<Step>();
        var lines = script.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var words = lines[i].Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length == 0) continue;
            var cmd = words[0].ToLowerInvariant();
            if (!Arity.TryGetValue(cmd, out var n) || (n >= 0 && words.Length - 1 != n) || (n < 0 && words.Length is < 2 or > 3))
                throw new FormatException($"Line {i + 1}: \"{lines[i].Trim()}\" is not a command.");
            steps.Add(new Step(i + 1, cmd, [.. words.Skip(1).Select(w => w.ToLowerInvariant())]));
        }
        return steps;
    }

    /// <param name="output">Starts (true) or stops (false) "stream" or "record" with the app's settings.</param>
    public static async Task Run(string script, Production show, Action<string, bool> output, CancellationToken ct = default)
    {
        var sw = show.Switcher;
        foreach (var s in Parse(script))
        {
            ct.ThrowIfCancellationRequested();
            var a = s.Args;
            switch (s.Command)
            {
                case "preview": sw.Preview = Input(show, a[0], s).Video ?? sw.Preview; break;
                case "program": sw.Preview = Input(show, a[0], s).Video ?? sw.Preview; sw.Cut(); break;
                case "cut": sw.Cut(); break;
                case "auto": sw.Auto(); break;
                case "transition":
                    sw.Kind = Enum.Parse<Transition>(a[0], ignoreCase: true);
                    if (a.Length > 1) sw.TransitionDuration = TimeSpan.FromMilliseconds(Number(a[1], s));
                    break;
                case "ftb": sw.FadeToBlack = Switch(a[0], sw.FadeToBlack, s); break;
                case "overlay":
                    var i = (int)Number(a[0], s) - 1;
                    if (i < 0 || i >= show.Layers.Count) throw new FormatException($"Line {s.Line}: there is no overlay {a[0]}.");
                    show.Layers[i].Visible = Switch(a[1], show.Layers[i].Visible, s);
                    break;
                case "mute" or "unmute": Audio(show, a[0], s).Muted = s.Command == "mute"; break;
                case "volume": Audio(show, a[0], s).Gain = (float)Math.Pow(10, Number(a[1].Replace("db", ""), s) / 20); break;
                case "wait": await Task.Delay(TimeSpan.FromMilliseconds(Number(a[0], s)), ct); break;
                case "stream" or "record": output(s.Command, Switch(a[0], false, s)); break;
            }
        }
    }

    static Input Input(Production show, string n, Step s)
    {
        var i = (int)Number(n, s) - 1;
        return i >= 0 && i < show.Inputs.Count ? show.Inputs[i] : throw new FormatException($"Line {s.Line}: there is no input {n}.");
    }

    static AudioSource Audio(Production show, string n, Step s) =>
        Input(show, n, s).Audio ?? throw new FormatException($"Line {s.Line}: input {n} has no audio.");

    static double Number(string v, Step s) =>
        double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : throw new FormatException($"Line {s.Line}: \"{v}\" is not a number.");

    static bool Switch(string v, bool current, Step s) => v switch
    {
        "on" or "start" => true,
        "off" or "stop" => false,
        "toggle" => !current,
        _ => throw new FormatException($"Line {s.Line}: use on, off or toggle."),
    };
}
