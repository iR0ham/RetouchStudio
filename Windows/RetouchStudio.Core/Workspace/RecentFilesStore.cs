using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RetouchStudio.Core.IO;

namespace RetouchStudio.Core.Workspace;

/// <summary>
/// One entry in the recent list. <paramref name="IsProject"/> tells the host
/// which open path to take, so a project that was renamed on disk still opens as
/// the kind of file it was recorded as.
/// </summary>
public sealed record RecentEntry(string Path, bool IsProject, string Name)
{
    /// <summary>
    /// The display name macOS uses. <c>RecentEntry.name</c> in
    /// <c>Sources/RetouchStudio/Models/AppSettings.swift</c> is
    /// <c>url.lastPathComponent</c>, which keeps the extension, so the row for a photo is
    /// "one.jpg" and not "one". Dropping the extension was the first guess here and it
    /// made two files that differ only by format read as the same entry to a person.
    /// </summary>
    public static string DisplayNameFor(string path) =>
        System.IO.Path.GetFileName(path);
}

/// <summary>
/// The recent-files list, stored the way the Windows host stores its other
/// per-user state: one JSON file under <c>%LOCALAPPDATA%\Retouch Studio</c>,
/// written atomically through a sibling temporary file, and read back tolerantly.
///
/// The rules are the macOS <c>RecentStore</c> rules so the two hosts agree:
/// newest first, eight entries, a repeat open moves the entry to the top instead
/// of adding a second one, and a path that no longer exists is dropped when the
/// list is read or written. Dropping a missing path is a list edit, never a file
/// operation - the store deletes nothing.
///
/// A file that cannot be parsed is treated as no history at all rather than
/// failing the launch: the next successful write replaces it.
/// </summary>
public sealed class RecentFilesStore
{
    /// <summary>The macOS <c>RecentStore.limit</c>. Eight is what fits the menu.</summary>
    public const int Limit = 8;

    public const string FileName = "recent-files.json";
    private const int FileVersion = 1;

    private readonly string _filePath;
    private readonly Func<string, bool> _exists;
    private readonly List<RecentEntry> _entries;

    public RecentFilesStore(string? directory = null, Func<string, bool>? exists = null)
    {
        Directory = directory ?? DefaultDirectory();
        _filePath = System.IO.Path.Combine(Directory, FileName);
        _exists = exists ?? File.Exists;
        _entries = Load();
    }

    /// <summary>Where <see cref="FileName"/> lives.</summary>
    public string Directory { get; }

    public string FilePath => _filePath;

    /// <summary>
    /// A tests-only view of the folder the host would use, so a check can name
    /// the location it expects without touching the real profile.
    /// </summary>
    public static string DefaultDirectory()
    {
        var overrideRoot = Environment.GetEnvironmentVariable("RETOUCHSTUDIO_RECENTS");
        if (!string.IsNullOrEmpty(overrideRoot))
        {
            return overrideRoot;
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return System.IO.Path.Combine(local, "Retouch Studio", "Recents");
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<RecentEntry> Entries => _entries;

    public bool HasEntries => _entries.Count > 0;

    /// <summary>
    /// Records a path the owner just opened. A repeat moves to the front, the
    /// list is trimmed to the limit, and paths that vanished are dropped, which is
    /// the same sequence the macOS store runs.
    /// </summary>
    public IReadOnlyList<RecentEntry> Record(string path, bool isProject)
    {
        var name = RecentEntry.DisplayNameFor(path);
        var existing = IndexOf(path);
        if (existing >= 0)
        {
            _entries.RemoveAt(existing);
        }
        _entries.Insert(0, new RecentEntry(path, isProject, name));
        if (_entries.Count > Limit)
        {
            _entries.RemoveRange(Limit, _entries.Count - Limit);
        }
        Prune();
        Save();
        return _entries;
    }

    /// <summary>Drops one path from the list. Used when an open fails outright.</summary>
    public bool Remove(string path)
    {
        var index = IndexOf(path);
        if (index < 0)
        {
            return false;
        }
        _entries.RemoveAt(index);
        Save();
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        Save();
    }

    /// <summary>
    /// Drops entries whose file is gone. Returns true when the list changed, so
    /// the caller knows a rewrite is owed.
    /// </summary>
    public bool Prune()
    {
        var removed = _entries.RemoveAll(entry => !_exists(entry.Path));
        return removed > 0;
    }

    /// <summary>
    /// Reads the list from disk. A missing, empty or malformed file is no
    /// history; a valid one is pruned first, so a launch never offers a path that
    /// is already gone.
    /// </summary>
    public static IReadOnlyList<RecentEntry> Read(string filePath, Func<string, bool>? exists = null)
    {
        var check = exists ?? File.Exists;
        try
        {
            if (JsonNode.Parse(File.ReadAllBytes(filePath)) is not JsonObject root ||
                root["entries"] is not JsonArray array)
            {
                return Array.Empty<RecentEntry>();
            }
            var list = new List<RecentEntry>();
            foreach (var node in array)
            {
                if (node is not JsonObject item ||
                    item["path"]?.GetValue<string>() is not { Length: > 0 } path)
                {
                    continue;
                }
                var isProject = item["project"]?.GetValue<bool>() ?? false;
                var name = item["name"]?.GetValue<string>();
                list.Add(new RecentEntry(path, isProject,
                                         string.IsNullOrEmpty(name) ? RecentEntry.DisplayNameFor(path) : name));
                if (list.Count >= Limit)
                {
                    break;
                }
            }
            return list.Where(entry => check(entry.Path)).ToArray();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or
                                     FormatException or IOException or UnauthorizedAccessException)
        {
            return Array.Empty<RecentEntry>();
        }
    }

    /// <summary>
    /// Writes the list through a sibling temporary file so an interrupted write
    /// leaves the previous list whole. A folder that cannot be created is not an
    /// error the owner can act on: recents are convenience, not content.
    /// </summary>
    public void Write(IReadOnlyList<RecentEntry> entries)
    {
        var root = new JsonObject
        {
            ["version"] = FileVersion,
            ["entries"] = new JsonArray(entries.Select(entry => (JsonNode)new JsonObject
            {
                ["path"] = entry.Path,
                ["project"] = entry.IsProject,
                ["name"] = entry.Name,
            }).ToArray()),
        };
        var bytes = Encoding.UTF8.GetBytes(root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
        }));
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var temporary = IO.TemporaryFiles.SiblingTempPath(_filePath);
            try
            {
                File.WriteAllBytes(temporary, bytes);
                IO.TemporaryFiles.Publish(temporary, _filePath);
            }
            catch (Exception)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception)
                {
                }
                throw;
            }
        }
        catch (Exception)
        {
            // The in-memory list still describes the session, so a write failure
            // costs the next launch its history and nothing else.
        }
    }

    private void Save() => Write(_entries);

    private List<RecentEntry> Load() => Read(_filePath, _exists).ToList();

    private int IndexOf(string path)
    {
        for (var index = 0; index < _entries.Count; index++)
        {
            if (string.Equals(_entries[index].Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }
        return -1;
    }
}
