using System.Globalization;
using System.Text;

namespace Vilco.Application.Codebases;

public enum DiffKind
{
    Same,
    Removed,
    Added,
}

/// <summary>The text ends with a line feed only when it is the last line of a file that does not end with one.</summary>
public sealed record DiffLine(DiffKind Kind, string Text);

public sealed record DiffHunk(int OldStart, int NewStart, IReadOnlyList<DiffLine> Lines);

/// <summary>Compares texts line by line with the algorithm of Myers, and writes patches that Git can apply.</summary>
public static class LineDiff
{
    private const int Context = 3;

    // Beyond this, the result would be unreadable, and finding it would be slow.
    private const int MaxDistance = 3000;

    /// <summary>Lines keep everything except their line feed, so a changed line ending is a change too.</summary>
    public static List<DiffLine> Compare(string before, string after)
    {
        var (old, current) = (Split(before), Split(after));
        var start = 0;
        while (start < old.Length && start < current.Length && old[start] == current[start])
        {
            start++;
        }

        var end = 0;
        while (end < old.Length - start && end < current.Length - start && old[^(end + 1)] == current[^(end + 1)])
        {
            end++;
        }

        List<DiffLine> lines = [.. old[..start].Select(line => new DiffLine(DiffKind.Same, line))];
        lines.AddRange(CompareMiddle(old[start..^end], current[start..^end]));
        lines.AddRange(old[^end..].Select(line => new DiffLine(DiffKind.Same, line)));
        return lines;
    }

    public static List<DiffHunk> Group(List<DiffLine> lines)
    {
        List<DiffHunk> hunks = [];
        var (oldLine, newLine) = (1, 1);
        var positions = lines.ConvertAll(line =>
        {
            var position = (oldLine, newLine);
            oldLine += line.Kind == DiffKind.Added ? 0 : 1;
            newLine += line.Kind == DiffKind.Removed ? 0 : 1;
            return position;
        });
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Kind == DiffKind.Same)
            {
                continue;
            }

            var first = Math.Max(0, index - Context);
            var last = index;
            for (var next = index; next < lines.Count && next - last <= 2 * Context; next++)
            {
                last = lines[next].Kind == DiffKind.Same ? last : next;
            }

            var count = Math.Min(lines.Count, last + Context + 1) - first;
            hunks.Add(new DiffHunk(positions[first].oldLine, positions[first].newLine, lines.GetRange(first, count)));
            index = first + count - 1;
        }

        return hunks;
    }

    /// <summary>Writes one file of a patch. Null stands for a file that does not exist.</summary>
    public static string WritePatch(string path, string? before, string? after)
    {
        var patch = new StringBuilder($"diff --git a/{path} b/{path}\n");
        patch.Append(before is null ? "new file mode 100644\n" : after is null ? "deleted file mode 100644\n" : string.Empty);
        var hunks = Group(Compare(before ?? string.Empty, after ?? string.Empty));
        if (hunks.Count == 0)
        {
            return patch.ToString();
        }

        // Git ends names that contain a space with a tab.
        var end = path.Contains(' ') ? "\t\n" : "\n";
        patch.Append(before is null ? "--- /dev/null\n" : $"--- a/{path}{end}");
        patch.Append(after is null ? "+++ /dev/null\n" : $"+++ b/{path}{end}");
        foreach (var hunk in hunks)
        {
            var oldCount = hunk.Lines.Count(line => line.Kind != DiffKind.Added);
            var newCount = hunk.Lines.Count(line => line.Kind != DiffKind.Removed);
            patch.Append(CultureInfo.InvariantCulture, $"@@ -{(oldCount == 0 ? hunk.OldStart - 1 : hunk.OldStart)},{oldCount} ");
            patch.Append(CultureInfo.InvariantCulture, $"+{(newCount == 0 ? hunk.NewStart - 1 : hunk.NewStart)},{newCount} @@\n");
            foreach (var line in hunk.Lines)
            {
                patch.Append(line.Kind switch { DiffKind.Added => '+', DiffKind.Removed => '-', _ => ' ' });
                patch.Append(line.Text).Append(line.Text.EndsWith('\n') ? "\\ No newline at end of file\n" : "\n");
            }
        }

        return patch.ToString();
    }

    private static string[] Split(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        if (text.EndsWith('\n'))
        {
            return text[..^1].Split('\n');
        }

        var lines = text.Split('\n');
        lines[^1] += '\n';
        return lines;
    }

    private static List<DiffLine> CompareMiddle(string[] old, string[] current)
    {
        var (size, target) = (old.Length + current.Length, old.Length - current.Length);
        var furthest = new int[(2 * Math.Min(size, MaxDistance)) + 3];
        var offset = furthest.Length / 2;
        List<int[]> history = [];
        for (var distance = 0; distance <= Math.Min(size, MaxDistance); distance++)
        {
            history.Add([.. furthest]);
            for (var diagonal = -distance; diagonal <= distance; diagonal += 2)
            {
                var goesDown = diagonal == -distance
                    || (diagonal != distance && furthest[offset + diagonal - 1] < furthest[offset + diagonal + 1]);
                var x = goesDown ? furthest[offset + diagonal + 1] : furthest[offset + diagonal - 1] + 1;
                while (x < old.Length && x - diagonal < current.Length && old[x] == current[x - diagonal])
                {
                    x++;
                }

                furthest[offset + diagonal] = x;
                if (diagonal == target && x >= old.Length)
                {
                    return Trace(history, offset, old, current);
                }
            }
        }

        return
        [
            .. old.Select(line => new DiffLine(DiffKind.Removed, line)),
            .. current.Select(line => new DiffLine(DiffKind.Added, line)),
        ];
    }

    private static List<DiffLine> Trace(List<int[]> history, int offset, string[] old, string[] current)
    {
        List<DiffLine> lines = [];
        var (x, y) = (old.Length, current.Length);
        for (var distance = history.Count - 1; distance >= 0; distance--)
        {
            var furthest = history[distance];
            var diagonal = x - y;
            var goesDown = diagonal == -distance
                || (diagonal != distance && furthest[offset + diagonal - 1] < furthest[offset + diagonal + 1]);
            var previousX = distance == 0 ? 0 : goesDown ? furthest[offset + diagonal + 1] : furthest[offset + diagonal - 1];
            var previousY = distance == 0 ? 0 : previousX - (goesDown ? diagonal + 1 : diagonal - 1);
            while (x > previousX && y > previousY)
            {
                lines.Add(new DiffLine(DiffKind.Same, old[--x]));
                y--;
            }

            if (distance > 0)
            {
                lines.Add(goesDown
                    ? new DiffLine(DiffKind.Added, current[--y])
                    : new DiffLine(DiffKind.Removed, old[--x]));
            }
        }

        lines.Reverse();
        return lines;
    }
}
