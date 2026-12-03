namespace ThixCleaner.Core.Machines;

/// <summary>
/// A registry in memory (the demo, the snapshots, the tests). Keys and value names are case-insensitive and keep their first spelling. Like on a
/// real computer, writing below HKLM needs administrator rights (<see cref="IsElevated"/>; <see cref="MachineWritesNeedAdmin"/> turns it off).
/// Thread-safe.
/// </summary>
public sealed class MemoryRegistry : IRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Node> _hives = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The process runs with administrator rights: HKLM can be changed.</summary>
    public bool IsElevated { get; set; }

    /// <summary>Changes below HKLM throw <see cref="UnauthorizedAccessException"/> unless <see cref="IsElevated"/> (default: on).</summary>
    public bool MachineWritesNeedAdmin { get; set; } = true;

    /// <summary>Adds a value (and its key) without any check (demo, tests).</summary>
    public void Seed(string key, RegistryValue value)
    {
        lock (_gate)
        {
            KeyAt(key, create: true)!.Values[value.Name] = value;
        }
    }

    /// <summary>Adds an empty key (demo, tests).</summary>
    public void SeedKey(string key)
    {
        lock (_gate)
        {
            KeyAt(key, create: true);
        }
    }

    /// <summary>A value the key names but that cannot be read (tests: a key that can never be snapshotted whole).</summary>
    public void SeedUnreadable(string key, string name)
    {
        lock (_gate)
        {
            KeyAt(key, create: true)!.Unreadable.Add(name);
        }
    }

    public bool KeyExists(string key)
    {
        lock (_gate)
        {
            return KeyAt(key, create: false) is not null;
        }
    }

    public IReadOnlyList<string> SubKeyNames(string key)
    {
        lock (_gate)
        {
            return KeyAt(key, create: false)?.Children.Values.Select(child => child.Name).ToList() ?? [];
        }
    }

    public IReadOnlyList<RegistryValue> Values(string key)
    {
        lock (_gate)
        {
            return KeyAt(key, create: false)?.Values.Values.ToList() ?? [];
        }
    }

    public IReadOnlyList<string> ValueNames(string key)
    {
        lock (_gate)
        {
            return KeyAt(key, create: false) is { } node ? [.. node.Values.Keys, .. node.Unreadable] : [];
        }
    }

    public RegistryValue? GetValue(string key, string name)
    {
        lock (_gate)
        {
            return KeyAt(key, create: false)?.Values.GetValueOrDefault(name);
        }
    }

    public void SetValue(string key, RegistryValue value)
    {
        lock (_gate)
        {
            EnsureWritable(key);
            var node = KeyAt(key, create: true)!;
            var name = node.Values.Keys.FirstOrDefault(existing => existing.Equals(value.Name, StringComparison.OrdinalIgnoreCase)) ?? value.Name;
            node.Values[name] = value with { Name = name };
            node.Unreadable.Remove(name);
        }
    }

    public bool DeleteValue(string key, string name)
    {
        lock (_gate)
        {
            if (KeyAt(key, create: false) is not { } node || !node.Values.ContainsKey(name))
            {
                return false;
            }

            EnsureWritable(key);
            return node.Values.Remove(name);
        }
    }

    public void CreateKey(string key)
    {
        lock (_gate)
        {
            if (KeyAt(key, create: false) is null)
            {
                EnsureWritable(key);
                KeyAt(key, create: true);
            }
        }
    }

    /// <summary>
    /// Like the real registry: a key whose tree holds a protected sub key (<see cref="Protect"/>) is deleted one sub key after the other until
    /// the protected one – then it throws, and what went before is gone.
    /// </summary>
    public bool DeleteKey(string key)
    {
        lock (_gate)
        {
            if (KeyAt(key, create: false) is not { Parent: { } parent } node)
            {
                return false;
            }

            EnsureWritable(key);
            if (DeleteTree(node))
            {
                parent.Children.Remove(node.Name);
            }

            return true;
        }
    }

    /// <summary>A key that cannot be deleted (owned by TrustedInstaller): deleting a tree with it stops there with <see cref="UnauthorizedAccessException"/>.</summary>
    public void Protect(string key)
    {
        lock (_gate)
        {
            _protected.Add(RegistryPath.Normalize(key));
        }
    }

    private readonly HashSet<string> _protected = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Deletes the sub keys depth first (true: the node itself may go now).</summary>
    private bool DeleteTree(Node node)
    {
        foreach (var child in node.Children.Values.OrderBy(child => child.Name, StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (DeleteTree(child))
            {
                node.Children.Remove(child.Name);
            }
        }

        if (_protected.Contains(PathOf(node)))
        {
            throw new UnauthorizedAccessException($"Zugriff verweigert: {PathOf(node)}");
        }

        return true;
    }

    private static string PathOf(Node node)
    {
        var names = new Stack<string>();
        for (var current = node; current is not null; current = current.Parent)
        {
            names.Push(current.Name);
        }

        return string.Join('\\', names);
    }

    /// <summary>
    /// Writes into the key and below it are refused for everyone (like a key Windows protects from programs, UCPD): reading stays possible
    /// (tests: a refused write is never escalated).
    /// </summary>
    public void DenyWrites(string key)
    {
        lock (_gate)
        {
            _writeProtected.Add(RegistryPath.Normalize(key));
        }
    }

    /// <summary>Writes into the key are allowed again (<see cref="DenyWrites"/>).</summary>
    public void AllowWrites(string key)
    {
        lock (_gate)
        {
            _writeProtected.Remove(RegistryPath.Normalize(key));
        }
    }

    private readonly HashSet<string> _writeProtected = new(StringComparer.OrdinalIgnoreCase);

    private void EnsureWritable(string key)
    {
        if (MachineWritesNeedAdmin && !IsElevated && RegistryPath.Hive(key) == "HKLM"
            || _writeProtected.Any(denied => RegistryPath.IsAtOrInside(key, denied)))
        {
            throw new UnauthorizedAccessException($"Zugriff verweigert: {RegistryPath.Normalize(key)}");
        }
    }

    private Node? KeyAt(string key, bool create)
    {
        var parts = RegistryPath.Normalize(key).Split('\\');
        if (!_hives.TryGetValue(parts[0], out var node))
        {
            if (!create)
            {
                return null;
            }

            node = new Node(parts[0], null);
            _hives[parts[0]] = node;
        }

        foreach (var part in parts.Skip(1))
        {
            if (!node.Children.TryGetValue(part, out var child))
            {
                if (!create)
                {
                    return null;
                }

                child = new Node(part, node);
                node.Children[part] = child;
            }

            node = child;
        }

        return node;
    }

    private sealed class Node(string name, Node? parent)
    {
        public string Name { get; } = name;

        public Node? Parent { get; } = parent;

        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, RegistryValue> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Names of values that cannot be read (<see cref="SeedUnreadable"/>).</summary>
        public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
