// PlumeFX viewer - GameData/PlumeFX/Settings.cfg: reads the PLUMEFX values into Cfg (with the comment of each key and the
// group it stands in) and writes changed values back into the same lines, so comments and layout stay as they are.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace PlumeFX
{
    internal class SettingEntry
    {
        public string key, group, comment = "";
        public FieldInfo field;
        public object fileValue;            // the value in the file (what "reset" goes back to)
        public float min, max;
        public int line;

        public object Current { get { return field.GetValue(null); } }
        public bool Changed { get { return !Equals(Current, fileValue); } }
    }

    internal class ViewerSettings
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Regex KeyLine = new Regex(@"^(\s*([A-Za-z_]\w*)\s*=\s*)([^/\s][^/]*?)?(\s*)(//.*)?$");
        static readonly Regex GroupLine = new Regex(@"^\s*//\s*---\s*(.+?)(\s*---|:|$)");

        // Slider ranges; keys not listed get 0 to 4x their value
        static readonly Dictionary<string, float[]> Ranges = new Dictionary<string, float[]>
        {
            { "steps", new[] { 8f, 256f } }, { "shadowSteps", new[] { 0f, 16f } }, { "maxVolumes", new[] { 0f, 1000f } },
            { "updateBudget", new[] { 1f, 200f } }, { "maxDistance", new[] { 1000f, 1000000f } }, { "brightness", new[] { 0f, 3f } },
            { "boil", new[] { 0f, 2f } }, { "thickness", new[] { 1f, 100f } }, { "fire", new[] { 0f, 10f } },
            { "flameLength", new[] { 0f, 30f } }, { "flameBoost", new[] { 0f, 40f } }, { "fireBoost", new[] { 0f, 5f } },
            { "jetDensity", new[] { 0f, 4f } }, { "glow", new[] { 0f, 5f } }, { "jetFlow", new[] { 0f, 100f } },
            { "densityCutoff", new[] { 0f, 0.05f } }, { "columnRadius", new[] { 0.5f, 10f } }, { "columnSpacing", new[] { 0.5f, 5f } },
            { "trailLife", new[] { 10f, 3000f } }, { "windDrift", new[] { 0f, 2f } }, { "windShear", new[] { 0f, 3f } },
            { "columnCloudStyle", new[] { 0f, 1f } }, { "columnFoot", new[] { 0f, 2f } }, { "groundSize", new[] { 0f, 3f } },
            { "groundDrift", new[] { 0f, 2f } }, { "groundRange", new[] { 0f, 40f } }, { "srbStrength", new[] { 0f, 2f } },
            { "keroloxStrength", new[] { 0f, 2f } }, { "methaloxStrength", new[] { 0f, 2f } }, { "hydrogenStrength", new[] { 0f, 2f } },
            { "resolution", new[] { 0.25f, 1f } }, { "flicker", new[] { 0f, 1f } }, { "crevice", new[] { 0f, 1f } },
        };

        public string path;
        public readonly List<SettingEntry> entries = new List<SettingEntry>();
        List<string> lines = new List<string>();
        string newline = "\r\n";

        public static ViewerSettings Load(string path)
        {
            ViewerSettings s = new ViewerSettings();
            s.path = path;
            if (!File.Exists(path)) return s;
            string text = File.ReadAllText(path);
            if (!text.Contains("\r\n")) s.newline = "\n";
            s.lines = new List<string>(text.Replace("\r\n", "\n").Split('\n'));
            if (s.lines.Count > 0 && s.lines[s.lines.Count - 1].Length == 0) s.lines.RemoveAt(s.lines.Count - 1);
            string group = "General";
            SettingEntry last = null;
            for (int i = 0; i < s.lines.Count; i++)
            {
                string l = s.lines[i];
                Match g = GroupLine.Match(l);
                if (g.Success) { group = Regex.Replace(g.Groups[1].Value, @"\s*\(.*$", "").Trim(); last = null; continue; }
                string trimmed = l.Trim();
                if (trimmed.StartsWith("//"))
                {
                    // an indented comment line continues the comment of the key above it
                    if (last != null && l.StartsWith("\t ")) last.comment += " " + trimmed.Substring(2).Trim();
                    else last = null;
                    continue;
                }
                Match m = KeyLine.Match(l);
                if (!m.Success || !m.Groups[3].Success) { last = null; continue; }
                FieldInfo f = typeof(Cfg).GetField(m.Groups[2].Value, BindingFlags.Static | BindingFlags.Public);
                if (f == null) { last = null; continue; }     // keys of the KSP side only (e.g. stockSurfaceFX)
                SettingEntry e = new SettingEntry();
                e.key = f.Name;
                e.field = f;
                e.group = group;
                e.line = i;
                e.comment = m.Groups[5].Success ? m.Groups[5].Value.Substring(2).Trim() : "";
                object v = Parse(f.FieldType, m.Groups[3].Value.Trim());
                if (v != null) f.SetValue(null, v);
                e.fileValue = f.GetValue(null);
                float[] r;
                if (Ranges.TryGetValue(e.key, out r)) { e.min = r[0]; e.max = r[1]; }
                else { e.min = 0f; e.max = Math.Max(1f, 4f * Convert.ToSingle(e.fileValue, Inv)); }
                s.entries.Add(e);
                last = e;
            }
            return s;
        }

        static object Parse(Type t, string text)
        {
            if (t == typeof(float)) { float f; return float.TryParse(text, NumberStyles.Float, Inv, out f) ? (object)f : null; }
            if (t == typeof(int)) { int i; return int.TryParse(text, NumberStyles.Integer, Inv, out i) ? (object)i : null; }
            if (t == typeof(bool)) { bool b; return bool.TryParse(text, out b) ? (object)b : null; }
            return null;
        }

        public static string Format(object v)
        {
            if (v is float) return ((float)v).ToString("0.####", Inv);
            if (v is bool) return (bool)v ? "true" : "false";
            return Convert.ToString(v, Inv);
        }

        // Writes the current values into their lines; the comment keeps its column where the new value fits
        public int Save()
        {
            int n = 0;
            foreach (SettingEntry e in entries)
            {
                Match m = KeyLine.Match(lines[e.line]);
                if (!m.Success) continue;
                string value = Format(e.Current);
                string comment = m.Groups[5].Success ? m.Groups[5].Value : "";
                string line = m.Groups[1].Value + value;
                if (comment.Length > 0)
                {
                    int column = m.Groups[1].Value.Length + m.Groups[3].Value.Length + m.Groups[4].Value.Length;
                    line += new string(' ', Math.Max(1, column - line.Length)) + comment;
                }
                if (line != lines[e.line]) n++;
                lines[e.line] = line;
                e.fileValue = e.Current;
            }
            File.WriteAllText(path, string.Join(newline, lines.ToArray()) + newline);
            return n;
        }

        public void ResetAll()
        {
            foreach (SettingEntry e in entries) e.field.SetValue(null, e.fileValue);
        }
    }
}
