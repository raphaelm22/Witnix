namespace Witnix.Core.Recordings;

/// A virtual folder of the library, "Clientes/Acme": one to three names, the same whatever the
/// case. Only metadata.json and folders.json know about folders; nothing moves on disk.
public sealed class FolderPath : IEquatable<FolderPath>
{
    public const int MaxDepth = 3, MaxName = 60;

    readonly string[] segments;

    FolderPath(string[] segments) => this.segments = segments;

    public IReadOnlyList<string> Segments => segments;
    public string Name => segments[^1];

    /// As shown to people: "Clientes › Acme".
    public string Display => string.Join(" › ", segments);

    /// As saved: "Clientes/Acme".
    public override string ToString() => string.Join('/', segments);

    /// A value read from a file, made to fit the rules: a recording is never hidden by it. Null
    /// when nothing is left of it.
    public static FolderPath? Parse(string? stored)
    {
        var names = (stored ?? "").Split('/', '\\').Select(Fit).Where(n => n.Length > 0).Take(MaxDepth).ToArray();
        return names.Length == 0 ? null : new FolderPath(names);
    }

    /// What the user typed ("/" between levels); null when it breaks a rule, which is said
    /// rather than changed.
    public static FolderPath? TryCreate(string typed)
    {
        if (typed.Contains('\\') || typed.Any(char.IsControl)) return null;
        var names = typed.Split('/').Select(n => n.Trim()).ToArray();
        return names.Length <= MaxDepth && names.All(n => n.Length is > 0 and <= MaxName) ? new FolderPath(names) : null;
    }

    static string Fit(string name)
    {
        name = string.Concat(name.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (name.Length <= MaxName) return name;
        var length = char.IsHighSurrogate(name[MaxName - 1]) ? MaxName - 1 : MaxName;
        return name[..length].TrimEnd();
    }

    /// The one above it; null for a top one.
    public FolderPath? Parent => segments.Length == 1 ? null : new FolderPath(segments[..^1]);

    /// The folder itself, or one inside it.
    public bool IsIn(FolderPath folder) => segments.Length >= folder.segments.Length
        && new FolderPath(segments[..folder.segments.Length]).Equals(folder);

    /// This folder, in `from` or below it, as it is once `from` is at `to` (null: what was in
    /// it goes to no folder). `TooDeep` when that would pass MaxDepth.
    public (FolderPath? Path, bool TooDeep) Rebase(FolderPath from, FolderPath? to)
    {
        string[] names = [.. to?.segments ?? [], .. segments[from.segments.Length..]];
        return names.Length > MaxDepth ? (null, true) : (names.Length == 0 ? null : new FolderPath(names), false);
    }

    /// This folder spelled as the existing ones are, level by level.
    public FolderPath Resolve(IEnumerable<FolderPath> existing)
    {
        var all = existing.ToList();
        var names = (string[])segments.Clone();
        for (var depth = 1; depth <= names.Length; depth++)
        {
            var prefix = new FolderPath(names[..depth]);
            if (all.FirstOrDefault(f => f.segments.Length >= depth && new FolderPath(f.segments[..depth]).Equals(prefix)) is { } same)
                Array.Copy(same.segments, names, depth);
        }
        return new FolderPath(names);
    }

    /// Every folder there is: the listed ones, those recordings are in and their parents, each
    /// followed by its own, by name. The first spelling given wins.
    public static IReadOnlyList<FolderPath> Union(IEnumerable<FolderPath> listed, IEnumerable<FolderPath> used)
    {
        var all = new List<FolderPath>();
        var seen = new HashSet<FolderPath>();
        foreach (var folder in listed.Concat(used))
        {
            var spelled = folder.Resolve(all);
            for (var depth = 1; depth <= spelled.segments.Length; depth++)
            {
                var path = new FolderPath(spelled.segments[..depth]);
                if (seen.Add(path)) all.Add(path);
            }
        }
        all.Sort(ByName);
        return all;
    }

    static int ByName(FolderPath a, FolderPath b)
    {
        for (var i = 0; i < Math.Min(a.segments.Length, b.segments.Length); i++)
            if (string.Compare(a.segments[i], b.segments[i], StringComparison.CurrentCultureIgnoreCase) is var order and not 0)
                return order;
        return a.segments.Length - b.segments.Length;
    }

    public bool Equals(FolderPath? other) => other is not null && segments.SequenceEqual(other.segments, StringComparer.OrdinalIgnoreCase);
    public override bool Equals(object? obj) => Equals(obj as FolderPath);
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(ToString());
}
