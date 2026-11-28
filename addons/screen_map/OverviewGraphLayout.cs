#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Quack.ScreenMap;

/// <summary>
/// Deterministic geometry for the overview. Positions are rectangle top-lefts.
/// The connection layout scores separation, route length and crossings.
/// </summary>
public static class OverviewGraphLayout
{
    public enum Mode { Connections = 0, Journey = 1, Hub = 2, Sections = 3 }

    public sealed class Item
    {
        public string Id = "";
        public Vector2 Size;
        public int Order;
    }

    private const float Gap = 220;
    private const float PortY = 136;
    private const float Epsilon = 0.01f;

    private sealed class Node
    {
        public string Id;
        public Vector2 Size;
        public int Order;
    }

    private readonly struct Box
    {
        public readonly float Left, Top, Right, Bottom;
        public Vector2 Center => new((Left + Right) / 2, (Top + Bottom) / 2);
        public Vector2 Output => new(Right, Top + PortY);
        public Vector2 Input => new(Left, Top + PortY);
        public Box(Vector2 position, Vector2 size)
        {
            Left = position.X; Top = position.Y;
            Right = Left + size.X; Bottom = Top + size.Y;
        }
    }

    public static Dictionary<string, Vector2> Calculate(Mode mode, IReadOnlyList<Item> items,
        IReadOnlyList<(string From, string To)> edges)
    {
        var nodes = Normalize(items);
        if (nodes.Count == 0) return new Dictionary<string, Vector2>(StringComparer.Ordinal);
        var known = nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var links = (edges ?? Array.Empty<(string From, string To)>())
            .Where(edge => edge.From != null && edge.To != null && edge.From != edge.To
                && known.Contains(edge.From) && known.Contains(edge.To)).Distinct().ToArray();
        return mode switch
        {
            Mode.Connections => Connections(nodes, links),
            Mode.Journey => Journey(nodes, links),
            Mode.Hub => AroundHub(nodes, links),
            _ => PackRows(nodes, SuggestedWidth(nodes)),
        };
    }

    private static List<Node> Normalize(IReadOnlyList<Item> items)
    {
        var result = new List<Node>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items ?? Array.Empty<Item>())
        {
            if (item == null || item.Id == null || !seen.Add(item.Id)) continue;
            result.Add(new Node { Id = item.Id, Size = SafeSize(item.Size), Order = item.Order });
        }
        return result.OrderBy(node => node.Order).ThenBy(node => node.Id, StringComparer.Ordinal).ToList();
    }

    private static Vector2 SafeSize(Vector2 size) => new(
        float.IsFinite(size.X) && size.X > 0 ? Math.Min(size.X, 1000000) : 282,
        float.IsFinite(size.Y) && size.Y > 0 ? Math.Min(size.Y, 1000000) : 748);

    private static float SuggestedWidth(IReadOnlyList<Node> nodes) => Math.Max(nodes.Max(node => node.Size.X),
        (float)Math.Sqrt(nodes.Sum(node => (double)(node.Size.X + Gap) * (node.Size.Y + Gap))) * 1.25f);

    private static Dictionary<string, Vector2> PackRows(IReadOnlyList<Node> nodes, float width,
        Vector2 origin = default)
    {
        var result = new Dictionary<string, Vector2>(StringComparer.Ordinal);
        float x = 0, y = 0, rowHeight = 0;
        foreach (var node in nodes)
        {
            if (x > 0 && x + node.Size.X > width)
            {
                x = 0; y += rowHeight + Gap; rowHeight = 0;
            }
            result[node.Id] = origin + new Vector2(x, y);
            x += node.Size.X + Gap;
            rowHeight = Math.Max(rowHeight, node.Size.Y);
        }
        return result;
    }

    private static Dictionary<string, Vector2> Journey(List<Node> nodes, (string From, string To)[] links)
    {
        var incoming = links.Select(link => link.To).ToHashSet(StringComparer.Ordinal);
        var outgoing = links.ToLookup(link => link.From, link => link.To, StringComparer.Ordinal);
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        var queue = new Queue<string>();

        void Start(string id)
        {
            if (depth.TryAdd(id, 0)) queue.Enqueue(id);
        }

        void Traverse()
        {
            while (queue.TryDequeue(out var current))
                foreach (string next in outgoing[current])
                    if (depth.TryAdd(next, depth[current] + 1)) queue.Enqueue(next);
        }

        foreach (var node in nodes.Where(node => !incoming.Contains(node.Id))) Start(node.Id);
        Traverse();
        // A component made entirely of cycles has no entry with zero incoming edges.
        foreach (var node in nodes)
        {
            Start(node.Id);
            Traverse();
        }

        var positions = new Dictionary<string, Vector2>(StringComparer.Ordinal);
        float x = 0;
        foreach (var column in nodes.GroupBy(node => depth[node.Id]).OrderBy(column => column.Key))
        {
            float y = 0;
            foreach (var node in column)
            {
                positions[node.Id] = new Vector2(x, y);
                y += node.Size.Y + Gap;
            }
            x += column.Max(node => node.Size.X) + Gap;
        }
        return positions;
    }

    internal static string HubId(IEnumerable<string> orderedIds, IEnumerable<(string From, string To)> links)
    {
        var neighbors = links.SelectMany(link => new[] { link, (From: link.To, To: link.From) })
            .Where(link => link.From != link.To).Distinct()
            .ToLookup(link => link.From, link => link.To, StringComparer.Ordinal);
        return orderedIds.OrderByDescending(id => neighbors[id].Count()).FirstOrDefault();
    }

    private static Dictionary<string, Vector2> AroundHub(List<Node> nodes, (string From, string To)[] links)
    {
        var hubId = HubId(nodes.Select(node => node.Id), links);
        var hub = nodes.First(node => node.Id == hubId);
        if (links.Length == 0) return PackRows(nodes, SuggestedWidth(nodes));

        var positions = new Dictionary<string, Vector2>(StringComparer.Ordinal) { [hub.Id] = hub.Size * -0.5f };
        var center = new Box(positions[hub.Id], hub.Size);
        var incoming = links.Where(link => link.To == hub.Id).Select(link => link.From).ToHashSet(StringComparer.Ordinal);
        var outgoing = links.Where(link => link.From == hub.Id).Select(link => link.To).ToHashSet(StringComparer.Ordinal);
        var left = nodes.Where(node => incoming.Contains(node.Id) && !outgoing.Contains(node.Id)).ToArray();
        var right = nodes.Where(node => outgoing.Contains(node.Id) && !incoming.Contains(node.Id)).ToArray();
        var top = nodes.Where(node => incoming.Contains(node.Id) && outgoing.Contains(node.Id)).ToArray();
        var bottom = nodes.Where(node => node != hub && !incoming.Contains(node.Id) && !outgoing.Contains(node.Id)).ToArray();

        void Column(Node[] column, bool isLeft)
        {
            float y = -(column.Sum(node => node.Size.Y) + Gap * (column.Length - 1)) / 2;
            foreach (var node in column)
            {
                positions[node.Id] = new Vector2(isLeft ? center.Left - Gap - node.Size.X : center.Right + Gap, y);
                y += node.Size.Y + Gap;
            }
        }

        Column(left, true);
        Column(right, false);
        float upper = positions.Values.Min(point => point.Y);
        float lower = nodes.Where(node => positions.ContainsKey(node.Id)).Max(node => positions[node.Id].Y + node.Size.Y);
        void Rows(Node[] row, bool isTop)
        {
            if (row.Length == 0) return;
            var packed = PackRows(row, SuggestedWidth(row));
            float width = row.Max(node => packed[node.Id].X + node.Size.X);
            float height = row.Max(node => packed[node.Id].Y + node.Size.Y);
            var offset = new Vector2(-width / 2, isTop ? upper - Gap - height : lower + Gap);
            foreach (var node in row) positions[node.Id] = packed[node.Id] + offset;
        }

        Rows(top, true);
        Rows(bottom, false);
        return positions;
    }

    private static Dictionary<string, Vector2> Connections(List<Node> nodes, (string From, string To)[] links)
    {
        var neighbors = nodes.ToDictionary(node => node.Id, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var (from, to) in links) { neighbors[from].Add(to); neighbors[to].Add(from); }
        if (links.Length == 0) return PackRows(nodes, SuggestedWidth(nodes));
        // Keep the interactive layout bounded as maps and their link counts grow.
        if (nodes.Count > 30 || links.Length > 100)
        {
            var packedNodes = new List<Node>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var byId = nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
            var queue = new Queue<string>();
            foreach (var node in nodes.OrderByDescending(node => neighbors[node.Id].Count))
            {
                if (visited.Add(node.Id)) queue.Enqueue(node.Id);
                while (queue.TryDequeue(out var id))
                {
                    packedNodes.Add(byId[id]);
                    foreach (var target in neighbors[id].OrderBy(other => byId[other].Order).ThenBy(other => other, StringComparer.Ordinal))
                        if (visited.Add(target)) queue.Enqueue(target);
                }
            }
            return PackRows(packedNodes, SuggestedWidth(packedNodes));
        }
        var remaining = new List<Node>(nodes);
        var positions = new Dictionary<string, Vector2>(StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            var node = remaining.OrderByDescending(candidate => neighbors[candidate.Id].Count(positions.ContainsKey))
                .ThenByDescending(candidate => neighbors[candidate.Id].Count).ThenBy(candidate => candidate.Order)
                .ThenBy(candidate => candidate.Id, StringComparer.Ordinal).First();
            if (positions.Count == 0) positions[node.Id] = Vector2.Zero;
            else
            {
                var candidates = CandidatePositions(node, nodes, positions);
                var best = Vector2.Zero;
                double bestCost = double.PositiveInfinity;
                foreach (var candidate in candidates)
                {
                    if (!Fits(node, candidate, nodes, positions)) continue;
                    positions[node.Id] = candidate;
                    var cost = LayoutCost(nodes, positions, links);
                    positions.Remove(node.Id);
                    if (cost < bestCost) { best = candidate; bestCost = cost; }
                }
                positions[node.Id] = double.IsFinite(bestCost) ? best : new Vector2(
                    nodes.Where(other => positions.ContainsKey(other.Id)).Max(other => positions[other.Id].X + other.Size.X) + Gap, 0);
            }
            remaining.Remove(node);
        }
        var packed = PackRows(nodes, SuggestedWidth(nodes));
        if (LayoutCost(nodes, packed, links) < LayoutCost(nodes, positions, links)) positions = packed;

        // Each accepted move lowers the score and preserves rectangle gaps.
        for (var pass = 0; pass < 3; pass++)
        {
            var changed = false;
            foreach (var node in nodes.OrderByDescending(node => neighbors[node.Id].Count).ThenBy(node => node.Order))
            {
                var original = positions[node.Id];
                var best = original;
                var bestCost = LayoutCost(nodes, positions, links);
                positions.Remove(node.Id);
                foreach (var candidate in CandidatePositions(node, nodes, positions))
                {
                    if (!Fits(node, candidate, nodes, positions)) continue;
                    positions[node.Id] = candidate;
                    var cost = LayoutCost(nodes, positions, links);
                    positions.Remove(node.Id);
                    if (cost + 0.1 < bestCost) { best = candidate; bestCost = cost; }
                }
                positions[node.Id] = best;
                changed |= best != original;
            }
            if (!changed) break;
        }
        var offset = new Vector2(positions.Values.Min(point => point.X), positions.Values.Min(point => point.Y));
        foreach (var id in positions.Keys.ToArray()) positions[id] -= offset;
        return positions;
    }

    private static IEnumerable<Vector2> CandidatePositions(Node node, List<Node> nodes,
        Dictionary<string, Vector2> positions)
    {
        var candidates = new HashSet<Vector2>();
        foreach (var other in nodes)
        {
            if (!positions.TryGetValue(other.Id, out var position)) continue;
            var box = new Box(position, other.Size);
            var ys = new[] { box.Top, box.Bottom - node.Size.Y, box.Center.Y - node.Size.Y / 2 };
            var xs = new[] { box.Left, box.Right - node.Size.X, box.Center.X - node.Size.X / 2 };
            foreach (var y in ys)
            {
                candidates.Add(new Vector2(box.Left - Gap - node.Size.X, y));
                candidates.Add(new Vector2(box.Right + Gap, y));
            }
            foreach (var x in xs)
            {
                candidates.Add(new Vector2(x, box.Top - Gap - node.Size.Y));
                candidates.Add(new Vector2(x, box.Bottom + Gap));
            }
        }
        return candidates.OrderBy(point => point.Y).ThenBy(point => point.X).ToArray();
    }

    private static bool Fits(Node node, Vector2 position, List<Node> nodes, Dictionary<string, Vector2> positions)
    {
        var box = new Box(position, node.Size);
        foreach (var other in nodes)
        {
            if (other.Id == node.Id || !positions.TryGetValue(other.Id, out var point)) continue;
            var obstacle = new Box(point, other.Size);
            if (box.Left < obstacle.Right + Gap - Epsilon && box.Right > obstacle.Left - Gap + Epsilon
                && box.Top < obstacle.Bottom + Gap - Epsilon && box.Bottom > obstacle.Top - Gap + Epsilon) return false;
        }
        return true;
    }

    private static double LayoutCost(List<Node> nodes, Dictionary<string, Vector2> positions,
        (string From, string To)[] links)
    {
        var boxes = nodes.Where(node => positions.ContainsKey(node.Id)).ToDictionary(node => node.Id,
            node => new Box(positions[node.Id], node.Size), StringComparer.Ordinal);
        var lines = new List<(string From, string To, Vector2 A, Vector2 B)>();
        double cost = 0;
        foreach (var (from, to) in links)
        {
            if (!boxes.TryGetValue(from, out var source) || !boxes.TryGetValue(to, out var target)) continue;
            var a = source.Output; var b = target.Input;
            cost += Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
            if (!links.Contains((to, from)) && b.X < a.X) cost += (a.X - b.X) * 0.3;
            foreach (var pair in boxes)
                if (pair.Key != from && pair.Key != to && SegmentCutsBox(a, b, pair.Value)) cost += 1800;
            // Reverse pairs represent the same undirected geometric chord here.
            // The connection router handles their directional branches.
            if (!lines.Any(line => line.From == to && line.To == from)) lines.Add((from, to, a, b));
        }
        for (var i = 0; i < lines.Count; i++)
            for (var j = i + 1; j < lines.Count; j++)
            {
                var a = lines[i]; var b = lines[j];
                if (a.From == b.From || a.From == b.To || a.To == b.From || a.To == b.To) continue;
                if (ProperIntersection(a.A, a.B, b.A, b.B)) cost += 1800;
            }
        if (boxes.Count > 0)
        {
            double width = boxes.Values.Max(box => box.Right) - boxes.Values.Min(box => box.Left);
            double height = boxes.Values.Max(box => box.Bottom) - boxes.Values.Min(box => box.Top);
            cost += (width + height) * 0.45 + width * height * 0.00008;
        }
        return cost;
    }

    private static bool SegmentCutsBox(Vector2 a, Vector2 b, Box box)
    {
        double low = 0, high = 1;
        bool Clip(double start, double delta, double min, double max)
        {
            if (Math.Abs(delta) < Epsilon) return start > min + Epsilon && start < max - Epsilon;
            var first = (min + Epsilon - start) / delta;
            var last = (max - Epsilon - start) / delta;
            if (first > last) (first, last) = (last, first);
            low = Math.Max(low, first); high = Math.Min(high, last);
            return low < high;
        }
        return Clip(a.X, b.X - a.X, box.Left, box.Right) && Clip(a.Y, b.Y - a.Y, box.Top, box.Bottom)
            && low < high && high > 0 && low < 1;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    private static bool ProperIntersection(Vector2 a, Vector2 b, Vector2 c, Vector2 d) =>
        Cross(b - a, c - a) * Cross(b - a, d - a) < -Epsilon
        && Cross(d - c, a - c) * Cross(d - c, b - c) < -Epsilon;

}
#endif
