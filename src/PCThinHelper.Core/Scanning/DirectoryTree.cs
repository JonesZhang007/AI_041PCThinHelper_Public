namespace PCThinHelper.Core.Scanning;

/// <summary>
/// 仅基于本次扫描的 FileEntry 构建目录聚合树（不额外扫盘）。
/// 自底向上累加字节/文件数/目录数，并保存 Top N 子项供钻取。
/// </summary>
public sealed class DirectoryTree
{
    /// <summary>目录树的扁平快照表示，避免 Parent/Children 循环引用进入 JSON。</summary>
    public sealed record TreeSnapshotNode(
        string Path,
        long Bytes,
        int FileCount,
        int DirCount,
        string? Parent,
        IReadOnlyList<string> JunkCategories,
        bool HasDuplicate,
        bool HasProtected);

    public sealed class Node
    {
        public Node(string fullPath) => FullPath = fullPath;

        public string FullPath { get; }

        public long Bytes { get; internal set; }

        public int FileCount { get; internal set; }

        public int DirCount { get; internal set; }

        public int Depth { get; internal set; }

        public Node? Parent { get; internal set; }

        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<Node> TopChildren { get; internal set; } = Array.Empty<Node>();

        public HashSet<string> JunkCategories { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool HasDuplicate { get; internal set; }

        public bool HasProtected { get; internal set; }
    }

    private readonly Dictionary<string, Node> _nodes;

    private DirectoryTree(Dictionary<string, Node> nodes) => _nodes = nodes;

    public IEnumerable<Node> AllNodes => _nodes.Values;

    public Node? Find(string fullPath) =>
        _nodes.TryGetValue(
            Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            out var node)
            ? node
            : null;

    public IReadOnlyList<Node> TopChildren(string fullPath) => Find(fullPath)?.TopChildren ?? Array.Empty<Node>();

    public IReadOnlyList<TreeSnapshotNode> ToSnapshot() => AllNodes
        .Select(n => new TreeSnapshotNode(
            n.FullPath,
            n.Bytes,
            n.FileCount,
            n.DirCount,
            n.Parent?.FullPath,
            n.JunkCategories.ToArray(),
            n.HasDuplicate,
            n.HasProtected))
        .ToArray();

    /// <summary>从扁平快照重建目录树，供复用上次扫描结果时的钻取页使用。</summary>
    public static DirectoryTree Rebuild(IEnumerable<TreeSnapshotNode> snapshot, int topN = 20)
    {
        var nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in snapshot)
        {
            var node = new Node(item.Path)
            {
                Bytes = item.Bytes,
                FileCount = item.FileCount,
                DirCount = item.DirCount,
                Depth = item.Path.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar),
                HasDuplicate = item.HasDuplicate,
                HasProtected = item.HasProtected
            };
            foreach (var category in item.JunkCategories)
            {
                node.JunkCategories.Add(category);
            }

            nodes[item.Path] = node;
        }

        foreach (var item in snapshot)
        {
            if (item.Parent is null ||
                !nodes.TryGetValue(item.Path, out var node) ||
                !nodes.TryGetValue(item.Parent, out var parent))
            {
                continue;
            }

            node.Parent = parent;
            parent.Children[node.FullPath] = node;
        }

        foreach (var node in nodes.Values)
        {
            node.TopChildren = node.Children.Values
                .OrderByDescending(c => c.Bytes)
                .ThenBy(c => c.FullPath, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(0, topN))
                .ToArray();
        }

        return new DirectoryTree(nodes);
    }

    public static DirectoryTree Build(IEnumerable<FileEntry> files, int topN = 20)
    {
        var nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        // 已完整链接到根目录的目录：同一目录下成千上万个文件时，祖先链只走一次。
        var linked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Node GetOrAdd(string path)
        {
            // FileEntry.FullPath 来自 FileInfo.FullName，已是绝对路径；GetFullPath 每次重算纯属浪费。
            var full = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!nodes.TryGetValue(full, out var node))
            {
                node = new Node(full)
                {
                    Depth = full.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar)
                };
                nodes[full] = node;
            }

            return node;
        }

        foreach (var file in files)
        {
            var directory = Path.GetDirectoryName(file.FullPath);
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var child = GetOrAdd(directory);
            if (linked.Add(child.FullPath))
            {
                LinkAncestors(child, GetOrAdd, linked);
            }

            child.Bytes += file.Bytes;
            child.FileCount++;

            var flags = EntryFlags.Parse(file.FlagsJson);
            if (!string.IsNullOrWhiteSpace(flags.Junk))
            {
                child.JunkCategories.Add(flags.Junk);
            }

            child.HasDuplicate |= flags.Duplicate;
            child.HasProtected |= flags.Protected;
        }

        foreach (var node in nodes.Values)
        {
            node.DirCount = node.Children.Count;
        }

        foreach (var node in nodes.Values.OrderByDescending(n => n.Depth))
        {
            var parent = node.Parent;
            if (parent is null)
            {
                continue;
            }

            parent.Bytes += node.Bytes;
            parent.FileCount += node.FileCount;
            parent.DirCount += node.DirCount;
            foreach (var category in node.JunkCategories)
            {
                parent.JunkCategories.Add(category);
            }

            parent.HasDuplicate |= node.HasDuplicate;
            parent.HasProtected |= node.HasProtected;
        }

        foreach (var node in nodes.Values)
        {
            node.TopChildren = node.Children.Values
                .OrderByDescending(c => c.Bytes)
                .ThenBy(c => c.FullPath, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(0, topN))
                .ToArray();
        }

        return new DirectoryTree(nodes);
    }

    private static void LinkAncestors(
        Node child,
        Func<string, Node> getOrAdd,
        HashSet<string> linked)
    {
        var current = child;
        while (true)
        {
            var parentPath = Path.GetDirectoryName(current.FullPath);
            if (string.IsNullOrWhiteSpace(parentPath) ||
                string.Equals(parentPath, current.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parent = getOrAdd(parentPath);
            parent.Children[current.FullPath] = current;
            current.Parent = parent;
            linked.Add(current.FullPath);

            // 祖先链此前已连到根目录，没必要为每个文件重复走同一条链。
            if (linked.Contains(parent.FullPath))
            {
                break;
            }

            current = parent;
            var root = Path.GetPathRoot(current.FullPath);
            if (string.Equals(root, current.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }

        linked.Add(current.FullPath);
    }
}
