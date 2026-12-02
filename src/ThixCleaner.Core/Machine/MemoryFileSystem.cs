using System.Text;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// A file system in memory – the demo computer, the snapshots and the tests (<see cref="IFileSystem"/>'s rules hold here too). Paths are
/// separator-agnostic ("C:\a/b" is "C:\a\b") and case-insensitive; a path keeps the spelling it was first created with and the style of its root
/// (drive and share: '\', "/": '/'), so a Windows and a Mac computer can both live in it. Files have a size and – when a test needs it – content;
/// without content they read as a pattern of their size (the same seed gives the same bytes: the duplicates of the demo).
///
/// It can also play what a real computer does: a folder that needs administrator rights (<see cref="NeedsAdmin"/>, readable once
/// <see cref="IsElevated"/>), a file in use (<see cref="SetInUse"/>), links (<see cref="AddLink"/>, never entered – nothing is behind them), the
/// owners of macOS (<see cref="UserId"/>, <see cref="SetOwner"/>). Thread-safe.
/// </summary>
public sealed class MemoryFileSystem : IFileSystem
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Node> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DriveSpace> _drives = [];

    /// <summary>The process runs with administrator rights: folders marked <see cref="NeedsAdmin"/> can be read and changed.</summary>
    public bool IsElevated { get; set; }

    /// <summary>The time of files written through <see cref="IFileSystem"/> (the demo and tests pin it).</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => AppClock.UtcNow;

    /// <summary>
    /// Like a real computer: what lies below a folder that needs administrator rights cannot even be looked at – <see cref="Info"/> throws
    /// <see cref="UnauthorizedAccessException"/> for it (lstat without the right to search the folder). The folder itself can be looked at.
    /// </summary>
    public bool DeniesLookupsBelowDenied { get; set; }

    /// <summary>Tests: called before a file or link is moved (source, target) – may throw like a crash, or change the files like another program.</summary>
    public Action<string, string>? BeforeMove { get; set; }

    /// <summary>
    /// macOS: the user id this process runs as – then every entry has an owner (<see cref="OwnerOf"/>): the one given with <see cref="SetOwner"/>,
    /// root (with the group of its folder) for what is made while <see cref="IsElevated"/>, else this user (group staff, 0755 / 0644). A move keeps
    /// the owner, like a rename. Null: owners are not played (Windows, most tests).
    /// </summary>
    public int? UserId { get; set; }

    // ---- Filling (demo, tests) ------------------------------------------------------------------------------------

    /// <summary>Adds a file (and the folders above it). Without content it reads as a pattern of its size, seeded by <paramref name="contentSeed"/> (default: its path).</summary>
    public FileEntry AddFile(string path, long length, DateTimeOffset? written = null, byte[]? content = null, string? contentSeed = null,
        FileAttributes attributes = FileAttributes.Normal)
    {
        lock (_gate)
        {
            var (parent, name) = ParentForNew(path, create: true, check: false);
            var node = parent.Children.TryGetValue(name, out var existing) && existing.Kind == FileEntryKind.File ? existing : Attach(parent, new Node(name, FileEntryKind.File));
            var time = written ?? Clock();
            node.Length = content?.Length ?? length;
            node.Content = content;
            node.Seed = contentSeed;
            node.Written = time;
            node.Created = time;
            node.Attributes = attributes;
            return ToEntry(node);
        }
    }

    /// <summary>Adds a UTF-8 text file.</summary>
    public FileEntry AddText(string path, string text, DateTimeOffset? written = null) =>
        AddFile(path, 0, written, Encoding.UTF8.GetBytes(text));

    /// <summary>Adds a folder (and the folders above it).</summary>
    public void AddFolder(string path, DateTimeOffset? written = null, FileAttributes attributes = FileAttributes.Normal)
    {
        lock (_gate)
        {
            var node = FolderAt(path, create: true, check: false);
            if (written is { } time)
            {
                node.Written = time;
                node.Created = time;
            }

            node.Attributes |= attributes;
        }
    }

    /// <summary>Adds a link (junction / symbolic link) that points to <paramref name="target"/>. Nothing is behind it here: it is never entered.</summary>
    public void AddLink(string path, string target, bool toFolder = true)
    {
        lock (_gate)
        {
            var (parent, name) = ParentForNew(path, create: true, check: false);
            var node = Attach(parent, new Node(name, FileEntryKind.Link) { LinkTarget = target, FolderLink = toFolder });
            node.Written = Clock();
            node.Created = node.Written;
        }
    }

    /// <summary>The folder (or file) can only be read and changed with administrator rights (<see cref="IsElevated"/>). Creates a missing folder.</summary>
    public void NeedsAdmin(string path)
    {
        lock (_gate)
        {
            var node = Find(path) ?? FolderAt(path, create: true, check: false);
            node.Denied = true;
        }
    }

    /// <summary>The file is in use by a program: it cannot be moved, deleted or read.</summary>
    public void SetInUse(string path, bool inUse = true)
    {
        lock (_gate)
        {
            var node = Find(path) ?? throw new FileNotFoundException("Nicht gefunden.", path);
            node.Locked = inUse;
        }
    }

    /// <summary>The owner of an entry (macOS) – with <paramref name="withContents"/> of everything below a folder too (files without the execute bits).</summary>
    public void SetOwner(string path, UnixOwner owner, bool withContents = false)
    {
        lock (_gate)
        {
            var node = Find(path) ?? throw new FileNotFoundException("Nicht gefunden.", path);
            ApplyOwner(node, owner, withContents);
        }
    }

    private static void ApplyOwner(Node node, UnixOwner owner, bool withContents)
    {
        node.Owner = node.Kind == FileEntryKind.File ? owner with { Mode = owner.Mode & ~0x49 } : owner; // 0111: no execute bits for a file
        if (!withContents)
        {
            return;
        }

        foreach (var child in node.Children.Values)
        {
            ApplyOwner(child, owner, withContents);
        }
    }

    /// <summary>Changes the time a file or folder was last written.</summary>
    public void SetWritten(string path, DateTimeOffset written)
    {
        lock (_gate)
        {
            var node = Find(path) ?? throw new FileNotFoundException("Nicht gefunden.", path);
            node.Written = written;
        }
    }

    public void AddDrive(DriveSpace drive)
    {
        lock (_gate)
        {
            _drives.RemoveAll(existing => MachinePath.AreEqual(existing.Root, drive.Root));
            _drives.Add(drive);
        }
    }

    // ---- IFileSystem ----------------------------------------------------------------------------------------------

    public FileEntry? Info(string path)
    {
        lock (_gate)
        {
            if (DeniesLookupsBelowDenied && !IsElevated && DeniedAbove(path))
            {
                throw Denied(path);
            }

            return Find(path) is { } node ? ToEntry(node) : null;
        }
    }

    /// <summary>Where the path really is: links on the way are followed here (only here – nothing else ever follows one); null when it is missing.</summary>
    public string? FinalPath(string path)
    {
        lock (_gate)
        {
            var current = path;
            for (var hops = 0; hops < 32; hops++)
            {
                var (rootKey, _, segments) = Parse(current);
                if (!_roots.TryGetValue(rootKey, out var node))
                {
                    return null;
                }

                string? next = null;
                for (var index = 0; index < segments.Count; index++)
                {
                    if (node.Kind != FileEntryKind.Folder || !node.Children.TryGetValue(segments[index], out var child))
                    {
                        return null;
                    }

                    if (child is { Kind: FileEntryKind.Link, LinkTarget: { Length: > 0 } target } && MachinePath.IsRooted(target))
                    {
                        next = MachinePath.Combine(target, string.Join('/', segments.Skip(index + 1)));
                        break;
                    }

                    node = child;
                }

                if (next is null)
                {
                    return PathOf(node);
                }

                current = next;
            }

            return null;
        }
    }

    /// <summary>The owner of the entry; null for nothing there and – as lstat's 4294967294 on a Mac – for nobody (an id below 0, e.g. -2).</summary>
    public UnixOwner? OwnerOf(string path)
    {
        lock (_gate)
        {
            return Find(path) is { } node && OwnerOfNode(node) is { UserId: >= 0, GroupId: >= 0 } owner ? owner : null;
        }
    }

    /// <summary>
    /// Gives a folder an owner (and a group, a mode – never a set-id bit), as the elevated helper does through a descriptor: only a real folder
    /// reached without a link on the way (a link or a file is refused), only with administrator rights or for the user's own folder.
    /// <see cref="BeforeOwnerChange"/> runs first; every change is in <see cref="OwnerChanges"/>.
    /// </summary>
    public void ChangeFolderOwner(string folder, int userId, int? groupId = null, int? mode = null)
    {
        BeforeOwnerChange?.Invoke(folder);
        lock (_gate)
        {
            if (Find(folder) is not { Kind: FileEntryKind.Folder } node)
            {
                throw new UnauthorizedAccessException($"{folder} is no folder reached without a link – not changed.");
            }

            var current = OwnerOfNode(node);
            if (!IsElevated && (current is null || current.UserId != UserId))
            {
                throw new UnauthorizedAccessException($"Zugriff verweigert: {folder}");
            }

            node.Owner = new UnixOwner(userId, groupId ?? current?.GroupId ?? 0, mode is { } bits ? bits & PermissionsAndSticky : current?.Mode ?? FolderMode);
            _ownerChanges.Add(new OwnerChange(PathOf(node), userId, groupId, mode));
        }
    }

    /// <summary>Tests: every owner change of <see cref="ChangeFolderOwner"/> in order, as it was asked for.</summary>
    public IReadOnlyList<OwnerChange> OwnerChanges
    {
        get
        {
            lock (_gate)
            {
                return [.. _ownerChanges];
            }
        }
    }

    /// <summary>Tests: called before an owner change (the folder) – may throw like a failing call, or change the files like another program.</summary>
    public Action<string>? BeforeOwnerChange { get; set; }

    private readonly List<OwnerChange> _ownerChanges = [];

    /// <summary>Permission bits and sticky (01777): what a folder can be given.</summary>
    private const int PermissionsAndSticky = 0x3FF;

    /// <summary>A folder this process may change: always when elevated; else not below a folder that needs administrator rights, and (owners played) its own or open to the group (the user is an administrator of the Mac) or to everybody.</summary>
    public bool CanWrite(string folder)
    {
        lock (_gate)
        {
            if (Find(folder) is not { Kind: FileEntryKind.Folder } node)
            {
                return false;
            }

            if (IsElevated)
            {
                return true;
            }

            if (IsDenied(node))
            {
                return false;
            }

            return UserId is not { } user || OwnerOfNode(node) is not { } owner || owner.UserId == user || (owner.Mode & GroupOrOtherWrite) != 0;
        }
    }

    private const int GroupOrOtherWrite = 0x12; // 0022

    private static readonly int FolderMode = Convert.ToInt32("755", 8);

    private static readonly int FileMode = Convert.ToInt32("644", 8);

    private UnixOwner? OwnerOfNode(Node node) =>
        node.Owner ?? (UserId is { } user ? new UnixOwner(user, UnixOwner.StaffGroupId, node.Kind == FileEntryKind.File ? FileMode : FolderMode) : null);

    /// <summary>What this process makes while elevated belongs to root, with the group of its folder (as on macOS).</summary>
    private void StampNew(Node node)
    {
        if (UserId is null || !IsElevated)
        {
            return;
        }

        var group = node.Parent is { } parent ? OwnerOfNode(parent)?.GroupId ?? 0 : 0;
        node.Owner = new UnixOwner(UnixOwner.RootUserId, group, node.Kind == FileEntryKind.File ? FileMode : FolderMode);
    }

    /// <summary>A folder above the path (not the path itself) needs administrator rights.</summary>
    private bool DeniedAbove(string path)
    {
        var (rootKey, _, segments) = Parse(path);
        if (!_roots.TryGetValue(rootKey, out var node))
        {
            return false;
        }

        foreach (var segment in segments)
        {
            if (node.Denied)
            {
                return true;
            }

            if (node.Kind != FileEntryKind.Folder || !node.Children.TryGetValue(segment, out var child))
            {
                return false;
            }

            node = child;
        }

        return false;
    }

    public bool FileExists(string path) => Info(path) is { Kind: FileEntryKind.File };

    public bool FolderExists(string path) => Info(path) is { Kind: FileEntryKind.Folder };

    public IEnumerable<FileEntry> List(string folder)
    {
        lock (_gate)
        {
            if (Find(folder) is not { Kind: FileEntryKind.Folder } node)
            {
                return [];
            }

            if (IsDenied(node))
            {
                throw Denied(folder);
            }

            return Ordered(node).Select(ToEntry).ToList();
        }
    }

    public IEnumerable<FileEntry> Enumerate(string folder, bool recursive = true, Action<string, Exception>? onError = null, CancellationToken cancellationToken = default)
    {
        Node? start;
        lock (_gate)
        {
            start = Find(folder);
        }

        if (start is not { Kind: FileEntryKind.Folder })
        {
            yield break;
        }

        var pending = new Stack<Node>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            List<(Node Node, FileEntry Entry)> children;
            string? deniedPath = null;
            lock (_gate)
            {
                if (IsDenied(current))
                {
                    deniedPath = PathOf(current);
                    children = [];
                }
                else
                {
                    children = Ordered(current).Select(child => (child, ToEntry(child))).ToList();
                }
            }

            if (deniedPath is not null)
            {
                onError?.Invoke(deniedPath, Denied(deniedPath));
                continue;
            }

            foreach (var (child, entry) in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return entry;
                if (recursive && child.Kind == FileEntryKind.Folder)
                {
                    pending.Push(child);
                }
            }
        }
    }

    public long SizeOf(string path, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Find(path) is { } node ? Size(node) : 0;
        }
    }

    public void CreateFolder(string path)
    {
        lock (_gate)
        {
            FolderAt(path, create: true, check: true);
        }
    }

    public void MoveFile(string source, string target)
    {
        BeforeMove?.Invoke(source, target);
        lock (_gate)
        {
            var node = Find(source) ?? throw new FileNotFoundException("Nicht gefunden.", source);
            if (node.Kind == FileEntryKind.Folder)
            {
                throw new IOException($"{source} is a folder: folders are moved file by file.");
            }

            EnsureChangeable(node, source);
            var (parent, name) = ParentForNew(target, create: false, check: true);
            if (parent.Children.ContainsKey(name))
            {
                throw new IOException($"{target} exists already.");
            }

            node.Parent!.Children.Remove(node.Name);
            node.Name = name;
            Attach(parent, node);
        }
    }

    public void CopyFile(string source, string target, bool overwrite = false)
    {
        lock (_gate)
        {
            var node = Find(source) ?? throw new FileNotFoundException("Nicht gefunden.", source);
            if (node.Kind != FileEntryKind.File)
            {
                throw new IOException($"{source} is no file.");
            }

            if (IsDenied(node))
            {
                throw Denied(source);
            }

            if (node.Locked)
            {
                throw InUse(source);
            }

            var (parent, name) = ParentForNew(target, create: false, check: true);
            if (parent.Children.TryGetValue(name, out var existing))
            {
                if (!overwrite || existing.Kind != FileEntryKind.File)
                {
                    throw new IOException($"{target} exists already.");
                }

                EnsureChangeable(existing, target);
                parent.Children.Remove(existing.Name);
            }

            var copy = Attach(parent, new Node(name, FileEntryKind.File));
            StampNew(copy);
            copy.Length = node.Length;
            copy.Content = node.Content?.ToArray();
            copy.Seed = node.Seed ?? SeedOf(node);
            copy.Written = node.Written;
            copy.Created = Clock();
            copy.Attributes = node.Attributes;
        }
    }

    public void DeleteFile(string path)
    {
        lock (_gate)
        {
            if (Find(path) is not { } node)
            {
                return;
            }

            if (node.Kind == FileEntryKind.Folder)
            {
                throw new IOException($"{path} is a folder.");
            }

            EnsureChangeable(node, path);
            node.Parent!.Children.Remove(node.Name);
            node.Parent = null;
        }
    }

    public bool DeleteEmptyFolder(string path)
    {
        lock (_gate)
        {
            if (Find(path) is not { Kind: FileEntryKind.Folder, Parent: not null } node || node.Children.Count > 0 || IsDenied(node))
            {
                return false;
            }

            node.Parent!.Children.Remove(node.Name);
            node.Parent = null;
            return true;
        }
    }

    public void DeleteFolder(string path)
    {
        lock (_gate)
        {
            if (Find(path) is not { } node)
            {
                return;
            }

            if (node.Parent is null)
            {
                throw new IOException("A drive cannot be deleted.");
            }

            if (IsDenied(node))
            {
                throw Denied(path);
            }

            if (FirstInUse(node) is { } inUse)
            {
                throw InUse(PathOf(inUse));
            }

            node.Parent.Children.Remove(node.Name);
            node.Parent = null;
        }
    }

    public Stream OpenRead(string path)
    {
        lock (_gate)
        {
            var node = Find(path) ?? throw new FileNotFoundException("Nicht gefunden.", path);
            if (node.Kind != FileEntryKind.File)
            {
                throw new UnauthorizedAccessException($"{path} is no file.");
            }

            if (IsDenied(node))
            {
                throw Denied(path);
            }

            if (node.Locked)
            {
                throw InUse(path);
            }

            return node.Content is { } content
                ? new MemoryStream(content, writable: false)
                : new PatternStream(node.Length, Hash(node.Seed ?? SeedOf(node)));
        }
    }

    public byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));

    public void WriteAllBytes(string path, byte[] bytes) => Write(path, bytes, append: false);

    public void WriteAllText(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text), append: false);

    public void AppendAllText(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text), append: true);

    public IReadOnlyList<DriveSpace> Drives()
    {
        lock (_gate)
        {
            return [.. _drives];
        }
    }

    /// <summary>The drive whose root holds the path (the deepest one: "/Volumes/Backup" before "/"); null when no drive was added.</summary>
    public DriveSpace? DriveOf(string path)
    {
        lock (_gate)
        {
            return _drives.Where(drive => MachinePath.IsAtOrInside(path, drive.Root))
                .OrderByDescending(drive => MachinePath.Normalize(drive.Root).Length)
                .FirstOrDefault();
        }
    }

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    private void Write(string path, byte[] bytes, bool append)
    {
        lock (_gate)
        {
            var (parent, name) = ParentForNew(path, create: true, check: true);
            if (!parent.Children.TryGetValue(name, out var node))
            {
                node = Attach(parent, new Node(name, FileEntryKind.File) { Created = Clock() });
                StampNew(node);
            }
            else if (node.Kind != FileEntryKind.File)
            {
                throw new IOException($"{path} is no file.");
            }
            else
            {
                EnsureChangeable(node, path);
            }

            var content = append ? (node.Content ?? []).Concat(bytes).ToArray() : bytes.ToArray();
            node.Content = content;
            node.Seed = null;
            node.Length = content.Length;
            node.Written = Clock();
        }
    }

    private void EnsureChangeable(Node node, string path)
    {
        if (IsDenied(node) || node.Parent is { } parent && IsDenied(parent))
        {
            throw Denied(path);
        }

        if (node.Locked)
        {
            throw InUse(path);
        }
    }

    private bool IsDenied(Node node)
    {
        if (IsElevated)
        {
            return false;
        }

        for (var current = node; current is not null; current = current.Parent)
        {
            if (current.Denied)
            {
                return true;
            }
        }

        return false;
    }

    private static Node? FirstInUse(Node node)
    {
        if (node.Locked)
        {
            return node;
        }

        return node.Kind != FileEntryKind.Folder ? null : node.Children.Values.Select(FirstInUse).FirstOrDefault(found => found is not null);
    }

    private static long Size(Node node) => node.Kind switch
    {
        FileEntryKind.File => node.Length,
        FileEntryKind.Folder => node.Children.Values.Sum(Size),
        _ => 0,
    };

    private static IEnumerable<Node> Ordered(Node folder) => folder.Children.Values.OrderBy(child => child.Name, StringComparer.OrdinalIgnoreCase);

    private Node? Find(string path)
    {
        var (rootKey, _, segments) = Parse(path);
        if (!_roots.TryGetValue(rootKey, out var node))
        {
            return null;
        }

        foreach (var segment in segments)
        {
            // nothing lies behind a file or a link: a link is never followed
            if (node.Kind != FileEntryKind.Folder || !node.Children.TryGetValue(segment, out var child))
            {
                return null;
            }

            node = child;
        }

        return node;
    }

    private Node FolderAt(string path, bool create, bool check)
    {
        var (rootKey, rootDisplay, segments) = Parse(path);
        return FolderAt(path, rootKey, rootDisplay, segments, create, check);
    }

    private Node FolderAt(string path, string rootKey, string rootDisplay, IEnumerable<string> segments, bool create, bool check)
    {
        if (!_roots.TryGetValue(rootKey, out var node))
        {
            if (!create)
            {
                throw new DirectoryNotFoundException($"{path} was not found.");
            }

            node = new Node(rootDisplay, FileEntryKind.Folder) { Written = Clock(), Created = Clock() };
            _roots[rootKey] = node;
        }

        foreach (var segment in segments)
        {
            if (node.Children.TryGetValue(segment, out var child))
            {
                if (child.Kind != FileEntryKind.Folder)
                {
                    throw new IOException($"{segment} in {path} is no folder.");
                }

                node = child;
                continue;
            }

            if (!create)
            {
                throw new DirectoryNotFoundException($"{path} was not found.");
            }

            if (check && IsDenied(node))
            {
                throw Denied(path);
            }

            node = Attach(node, new Node(segment, FileEntryKind.Folder) { Written = Clock(), Created = Clock() });
            StampNew(node);
        }

        return node;
    }

    private (Node Parent, string Name) ParentForNew(string path, bool create, bool check)
    {
        var (rootKey, rootDisplay, segments) = Parse(path);
        if (segments.Count == 0)
        {
            throw new IOException($"{path} has no folder.");
        }

        var name = segments[^1];
        var parent = FolderAt(path, rootKey, rootDisplay, segments.Take(segments.Count - 1), create, check);
        if (check && IsDenied(parent))
        {
            throw Denied(path);
        }

        return (parent, name);
    }

    private static Node Attach(Node parent, Node node)
    {
        node.Parent = parent;
        parent.Children[node.Name] = node;
        return node;
    }

    private FileEntry ToEntry(Node node)
    {
        var attributes = node.Kind switch
        {
            FileEntryKind.Folder => node.Attributes | FileAttributes.Directory,
            FileEntryKind.Link => node.Attributes | FileAttributes.ReparsePoint | (node.FolderLink ? FileAttributes.Directory : 0),
            _ => node.Attributes == 0 ? FileAttributes.Normal : node.Attributes,
        };
        if (node.Kind != FileEntryKind.File)
        {
            attributes &= ~FileAttributes.Normal;
        }

        return new FileEntry(PathOf(node), node.Kind, node.Kind == FileEntryKind.File ? node.Length : 0, node.Written, attributes)
        {
            CreationTime = node.Created,
            LastAccessTime = node.Written,
            LinkTarget = node.LinkTarget,
            IsFolderLink = node.Kind == FileEntryKind.Link && node.FolderLink,
        };
    }

    private static string PathOf(Node node)
    {
        var names = new Stack<string>();
        var current = node;
        while (current.Parent is not null)
        {
            names.Push(current.Name);
            current = current.Parent;
        }

        var root = current.Name;
        if (names.Count == 0)
        {
            return root;
        }

        var separator = root.StartsWith('/') && !root.StartsWith("//", StringComparison.Ordinal) ? "/" : "\\";
        var prefix = root.EndsWith('\\') || root.EndsWith('/') ? root : root + separator;
        return prefix + string.Join(separator, names);
    }

    private string SeedOf(Node node) => PathOf(node).ToUpperInvariant();

    /// <summary>The root (key and how it is written) and the names below it; "." and ".." are resolved, both separators work.</summary>
    private static (string RootKey, string RootDisplay, List<string> Segments) Parse(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A path is needed.", nameof(path));
        }

        var text = path.Trim();
        string rootKey;
        string rootDisplay;
        string rest;
        char[] separators = ['\\', '/'];
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':')
        {
            rootKey = char.ToUpperInvariant(text[0]) + ":";
            rootDisplay = rootKey + "\\";
            rest = text[2..];
        }
        else if (text.Length > 2 && text[0] is '\\' or '/' && text[1] is '\\' or '/')
        {
            var parts = text[2..].Split(separators, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                throw new ArgumentException($"{path} names no share.", nameof(path));
            }

            rootKey = $"\\\\{parts[0]}\\{parts[1]}";
            rootDisplay = rootKey;
            rest = string.Join('\\', parts.Skip(2));
        }
        else if (text[0] is '/' or '\\')
        {
            rootKey = "/";
            rootDisplay = "/";
            rest = text;
        }
        else
        {
            throw new ArgumentException($"{path} is no absolute path.", nameof(path));
        }

        var segments = new List<string>();
        foreach (var segment in rest.Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }

                continue;
            }

            segments.Add(segment);
        }

        return (rootKey, rootDisplay, segments);
    }

    private static UnauthorizedAccessException Denied(string path) => new($"Zugriff verweigert: {path}");

    private static IOException InUse(string path) => new($"Die Datei wird von einem anderen Programm verwendet: {path}");

    private static ulong Hash(string text)
    {
        // FNV-1a, 64 bit: the same seed gives the same bytes
        var hash = 14695981039346656037UL;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        return hash == 0 ? 1 : hash;
    }

    private sealed class Node(string name, FileEntryKind kind)
    {
        public string Name { get; set; } = name;

        public FileEntryKind Kind { get; } = kind;

        public Node? Parent { get; set; }

        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        public long Length { get; set; }

        public byte[]? Content { get; set; }

        public string? Seed { get; set; }

        public DateTimeOffset Written { get; set; }

        public DateTimeOffset Created { get; set; }

        public FileAttributes Attributes { get; set; }

        public string? LinkTarget { get; init; }

        public bool FolderLink { get; init; }

        public bool Denied { get; set; }

        public bool Locked { get; set; }

        /// <summary>The owner of the entry (macOS); null: the user of <see cref="UserId"/>.</summary>
        public UnixOwner? Owner { get; set; }
    }

    /// <summary>The content of a file without content: a xorshift pattern of its length (the same seed gives the same bytes).</summary>
    private sealed class PatternStream(long length, ulong seed) : Stream
    {
        private long _position;
        private ulong _state = seed;
        private ulong _current;
        private int _left;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var available = (int)Math.Min(count, length - _position);
            for (var index = 0; index < available; index++)
            {
                if (_left == 0)
                {
                    _state ^= _state << 13;
                    _state ^= _state >> 7;
                    _state ^= _state << 17;
                    _current = _state;
                    _left = 8;
                }

                buffer[offset + index] = (byte)_current;
                _current >>= 8;
                _left--;
            }

            _position += available;
            return available;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>An owner change of <see cref="MemoryFileSystem.ChangeFolderOwner"/> as it was asked for (null: the group or mode kept).</summary>
public sealed record OwnerChange(string Folder, int UserId, int? GroupId, int? Mode)
{
    /// <summary>"0:80", or "501" when the group is kept.</summary>
    public string Ids => GroupId is { } group ? $"{UserId}:{group}" : $"{UserId}";

    /// <summary>"0755", or null when the mode is kept.</summary>
    public string? ModeText => Mode is { } mode ? Convert.ToString(mode, 8).PadLeft(4, '0') : null;
}
