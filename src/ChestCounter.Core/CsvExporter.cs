using System.Globalization;
using System.Text;

namespace ChestCounter.Core;

public static class CsvExporter
{
    /// <summary>One row per match (counted chests by type), then the manual adjustments.</summary>
    public static string Export(ChestDatabase db)
    {
        var overrides = db.GetClassOverrides();
        var matches = db.GetMatches().OrderBy(m => m.RecordedAt ?? m.ImportedAt).ToList();
        var types = matches.SelectMany(m => m.Chests).Where(c => ChestDatabase.IsIncluded(c.ClassPath, overrides))
            .Select(c => c.ChestType).Distinct().OrderBy(t => t).ToList();

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", new[] { "date", "file", "status", "playlist", "total" }.Concat(types).Select(Esc)));
        foreach (var m in matches)
        {
            var counted = m.Chests.Where(c => ChestDatabase.IsIncluded(c.ClassPath, overrides)).ToList();
            var row = new List<string>
            {
                (m.RecordedAt ?? m.ImportedAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                m.FileName,
                m.Status == MatchStatus.Ok ? "counted" : "failed: " + m.Error,
                m.Playlist ?? "",
                m.Status == MatchStatus.Ok ? counted.Sum(c => c.Count).ToString(CultureInfo.InvariantCulture) : "",
            };
            row.AddRange(types.Select(t => counted.Where(c => c.ChestType == t).Sum(c => c.Count).ToString(CultureInfo.InvariantCulture)));
            sb.AppendLine(string.Join(",", row.Select(Esc)));
        }

        sb.AppendLine();
        sb.AppendLine("manual adjustment date,chest type,change,note");
        foreach (var a in db.GetAdjustments().OrderBy(a => a.At))
        {
            sb.AppendLine(string.Join(",", new[] { a.At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), a.ChestType, a.Delta.ToString("+0;-0", CultureInfo.InvariantCulture), a.Note ?? "" }.Select(Esc)));
        }
        return sb.ToString();
    }

    private static string Esc(string s) =>
        s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
