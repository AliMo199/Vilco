using System.IO.Compression;
using System.Text;

namespace Vilco.Application.Codebases;

public sealed record CodeLimits
{
    public long MaxArchiveBytes { get; init; } = 50 * 1024 * 1024;

    public int MaxFiles { get; init; } = 20_000;

    public long MaxUncompressedBytes { get; init; } = 300 * 1024 * 1024;

    /// <summary>Longer files are data or built output. They stay in the project but are not edited.</summary>
    public int MaxTextBytes { get; init; } = 400_000;

    /// <summary>What the sandbox takes.</summary>
    public long MaxCheckBytes { get; init; } = 40 * 1024 * 1024;

    public decimal MaxCostPerChangeUsd { get; init; } = 2;
}

/// <summary>The message is safe to show.</summary>
public sealed class CodeRejectedException(string message) : Exception(message);

public enum CodeFileKind
{
    Text,

    /// <summary>Pictures, fonts and other data, and texts that are too long.</summary>
    Data,

    /// <summary>Can contain a password or key. It never goes to an AI service or into the sandbox.</summary>
    Withheld,

    /// <summary>Built or downloaded, for example node_modules.</summary>
    Ignored,
}

/// <summary>Text is null for everything but texts. Bytes are only kept for data that the checks need.</summary>
public sealed record CodeFile(string Path, CodeFileKind Kind, string? Text, byte[]? Bytes, bool HasByteOrderMark = false);

/// <summary>Path and new text. A null text deletes the file.</summary>
public sealed record CodeEdit(string Path, string? Text);

/// <summary>
/// Reads and writes archives of source code. An archive is untrusted: sizes in it can lie, and names can point elsewhere.
/// Nothing is ever unpacked to the disk of the server.
/// </summary>
public sealed class CodeArchive
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly byte[] _content;

    private CodeArchive(byte[] content, string root, IReadOnlyList<CodeFile> files)
    {
        _content = content;
        Root = root;
        Files = files;
    }

    /// <summary>The one folder around everything, as in archives from GitHub. Paths leave it out.</summary>
    public string Root { get; }

    public IReadOnlyList<CodeFile> Files { get; }

    public static CodeArchive Read(byte[] content, CodeLimits limits)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
            if (archive.Entries.Count > limits.MaxFiles)
            {
                throw new CodeRejectedException($"The archive has more than {limits.MaxFiles} files. Leave out node_modules and built files.");
            }

            var entries = archive.Entries.Where(entry => !IsFolder(entry)).ToList();
            var names = entries.ConvertAll(entry => Normalize(entry.FullName));
            if (names.Find(name => !CodeRules.IsSafePath(name)) is { } unsafeName)
            {
                throw new CodeRejectedException($"The archive contains a file name that is not allowed: {Shorten(unsafeName)}");
            }

            if (names.Count != names.Distinct(StringComparer.OrdinalIgnoreCase).Count())
            {
                throw new CodeRejectedException("The archive contains two files whose names differ only in upper and lower case.");
            }

            if (entries.Find(IsLink) is { } link)
            {
                throw new CodeRejectedException($"The archive contains a link, which is not supported: {Shorten(link.FullName)}");
            }

            var root = FindRoot(names);
            var left = limits.MaxUncompressedBytes;
            List<CodeFile> files = [];
            for (var index = 0; index < entries.Count; index++)
            {
                var path = names[index][root.Length..];
                var bytes = ReadBytes(entries[index], ref left);
                files.Add(Classify(path, bytes, limits));
            }

            return files.Exists(file => file.Kind == CodeFileKind.Text)
                ? new CodeArchive(content, root, [.. files.OrderBy(file => file.Path, StringComparer.Ordinal)])
                : throw new CodeRejectedException("The archive contains no source code.");
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or EndOfStreamException)
        {
            throw new CodeRejectedException("This is not a ZIP archive that Vilco can read. Encrypted archives are not supported.");
        }
    }

    /// <summary>The texts after some edits, by path.</summary>
    public Dictionary<string, string> ReadTexts(IEnumerable<CodeEdit> edits)
    {
        var texts = Files.Where(file => file.Kind == CodeFileKind.Text)
            .ToDictionary(file => file.Path, file => file.Text!, StringComparer.Ordinal);
        foreach (var edit in edits)
        {
            if (edit.Text is null)
            {
                texts.Remove(edit.Path);
            }
            else
            {
                texts[edit.Path] = edit.Text;
            }
        }

        return texts;
    }

    /// <summary>Copies the archive with some edits. Every other file stays byte for byte the same.</summary>
    public byte[] Write(IReadOnlyCollection<CodeEdit> edits)
    {
        var pending = edits.ToDictionary(edit => edit.Path, StringComparer.Ordinal);
        var marked = Files.Where(file => file.HasByteOrderMark).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var buffer = new MemoryStream();
        using (var target = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var source = new ZipArchive(new MemoryStream(_content), ZipArchiveMode.Read))
        {
            foreach (var entry in source.Entries)
            {
                var name = Normalize(entry.FullName);
                var path = name.StartsWith(Root, StringComparison.Ordinal) ? name[Root.Length..] : name;
                var isEdited = !IsFolder(entry) && pending.Remove(path, out var edit) ? edit : null;
                if (isEdited is { Text: null })
                {
                    continue;
                }

                var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                copy.LastWriteTime = entry.LastWriteTime;
                copy.ExternalAttributes = entry.ExternalAttributes;
                using var output = copy.Open();
                if (isEdited is not null)
                {
                    WriteText(output, isEdited.Text!, marked.Contains(path));
                    continue;
                }

                using var input = entry.Open();
                input.CopyTo(output);
            }

            foreach (var edit in pending.Values.Where(edit => edit.Text is not null))
            {
                using var output = target.CreateEntry(Root + edit.Path, CompressionLevel.Optimal).Open();
                WriteText(output, edit.Text!, hasByteOrderMark: false);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Gives a text back the line endings of its file. Lines that stayed keep their own, even in a mixed file.</summary>
    public static string RestoreLineEndings(string original, string edited)
    {
        if (!original.Contains('\r'))
        {
            return edited;
        }

        var usual = original.Split("\r\n").Length - 1 > original.Count(character => character == '\n') / 2 ? "\r" : string.Empty;
        var kept = new Queue<string>(original.Split('\n'));
        var result = new StringBuilder(edited.Length + 1000);
        foreach (var line in LineDiff.Compare(original.Replace("\r\n", "\n", StringComparison.Ordinal), edited))
        {
            var ending = line.Kind == DiffKind.Added ? usual : kept.Dequeue().EndsWith('\r') ? "\r" : string.Empty;
            if (line.Kind == DiffKind.Removed)
            {
                continue;
            }

            result.Append(line.Text.EndsWith('\n') ? line.Text[..^1] : line.Text + ending + "\n");
        }

        return result.ToString();
    }

    private static CodeFile Classify(string path, byte[] bytes, CodeLimits limits)
    {
        if (CodeRules.IsIgnored(path))
        {
            return new CodeFile(path, CodeFileKind.Ignored, null, null);
        }

        if (CodeRules.HasSecretName(path))
        {
            return new CodeFile(path, CodeFileKind.Withheld, null, null);
        }

        if (bytes.Length > limits.MaxTextBytes && !path.EndsWith("package-lock.json", StringComparison.Ordinal))
        {
            return new CodeFile(path, CodeFileKind.Data, null, bytes);
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return new CodeFile(path, CodeFileKind.Data, null, bytes);
        }

        if (text.Contains('\0'))
        {
            return new CodeFile(path, CodeFileKind.Data, null, bytes);
        }

        var isMarked = text.StartsWith('\uFEFF');
        text = isMarked ? text[1..] : text;
        return CodeRules.HasSecret(path, text)
            ? new CodeFile(path, CodeFileKind.Withheld, null, null)
            : new CodeFile(path, CodeFileKind.Text, text, null, isMarked);
    }

    private static byte[] ReadBytes(ZipArchiveEntry entry, ref long left)
    {
        using var input = entry.Open();
        var buffer = new MemoryStream();
        var part = new byte[81_920];
        int read;
        while ((read = input.Read(part)) > 0)
        {
            left -= read;
            if (left < 0)
            {
                throw new CodeRejectedException("The unpacked files are too large.");
            }

            buffer.Write(part, 0, read);
        }

        return buffer.ToArray();
    }

    private static void WriteText(Stream output, string text, bool hasByteOrderMark)
    {
        if (hasByteOrderMark)
        {
            output.Write(Encoding.UTF8.GetPreamble());
        }

        output.Write(StrictUtf8.GetBytes(text));
    }

    private static string FindRoot(List<string> names)
    {
        var slash = names.Count == 0 ? -1 : names[0].IndexOf('/');
        var root = slash < 0 ? string.Empty : names[0][..(slash + 1)];
        return root.Length > 0 && names.TrueForAll(name => name.StartsWith(root, StringComparison.Ordinal)) ? root : string.Empty;
    }

    // Some programs on Windows write archives with the wrong slash.
    private static string Normalize(string name) => name.Replace('\\', '/');

    private static bool IsFolder(ZipArchiveEntry entry) => entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');

    // The upper half holds the Unix mode, where 0xA000 stands for a symbolic link.
    private static bool IsLink(ZipArchiveEntry entry) => ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000;

    private static string Shorten(string name) => name.Length > 100 ? name[..100] : name;
}
