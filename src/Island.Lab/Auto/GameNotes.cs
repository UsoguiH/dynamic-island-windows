using System.IO;
using System.Text;

namespace Island.Lab.Auto;

/// <summary>
/// What he has found out about a game while playing it, kept for the next time: a few short lines per game ("F opens
/// doors", "the pause menu comes up when the window loses the keyboard; Resume is its first button"). Claude writes
/// them (the "note" of an answer) and is shown them again in later runs, so that something he had to work out once is
/// known the second time. They are his own observations and are shown to him as that: never as orders, and nothing in
/// them loosens a rule (everything he does still goes through the gate).
/// </summary>
public static class GameNotes
{
    const int Max = 24, Longest = 140;
    static readonly object Gate = new();

    static string Folder => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(SkillStore.Root)) ?? SkillStore.Root, "games");

    static string FileOf(string exe)
    {
        var sb = new StringBuilder();
        foreach (char c in Path.GetFileNameWithoutExtension(exe.Trim()).ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        return Path.Combine(Folder, (sb.Length > 0 ? sb.ToString() : "game") + ".txt");
    }

    /// <summary>The notes about the game with this program name, oldest first.</summary>
    public static List<string> Of(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return new();
        lock (Gate)
        {
            try
            {
                string file = FileOf(exe);
                return File.Exists(file) ? File.ReadAllLines(file).Select(Clean).Where(l => l.Length > 0).TakeLast(Max).ToList() : new();
            }
            catch { return new(); }
        }
    }

    /// <summary>Keeps a note (one line). False when it says nothing new.</summary>
    public static bool Add(string exe, string note)
    {
        note = Clean(note);
        if (string.IsNullOrWhiteSpace(exe) || note.Length < 6) return false;
        lock (Gate)
        {
            try
            {
                var all = Of(exe);
                string key = Key(note);
                if (key.Length < 4) return false;
                // (the same thing said again, or said shorter: nothing new. Said longer: it takes the old one's place)
                for (int i = 0; i < all.Count; i++)
                {
                    string k = Key(all[i]);
                    if (k == key || k.Contains(key)) return false;
                    if (key.Contains(k)) { all[i] = note; Write(exe, all); return true; }
                }
                all.Add(note);
                while (all.Count > Max) all.RemoveAt(0);
                Write(exe, all);
                return true;
            }
            catch { return false; }
        }
    }

    static void Write(string exe, List<string> all)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllLines(FileOf(exe), all);
    }

    static string Clean(string s)
    {
        s = (s ?? "").ReplaceLineEndings(" ").Trim().Trim('-', '•', ' ');
        return s.Length > Longest ? s[..Longest].TrimEnd() : s;
    }

    static string Key(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
