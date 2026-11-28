#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Quack.ScreenMap;

/// <summary>
/// Pure, deterministic overview geometry. A reciprocal pair owns one smooth trunk,
/// with short forks to distinct adjacent input/output contacts on each frame.
/// This bounded heuristic also returns finite routes for manually overlapping frames.
/// </summary>
public static class OverviewConnections
{
    public sealed class Endpoint
    {
        public Vector2 Input, Output, Junction, Outward;
        // Both orientations are useful directly to the renderer and to Path().
        public Vector2[] InputBranch, OutputBranch;
    }

    public sealed class Connection
    {
        public string A, B;
        public bool AToB, BToA;
        public Endpoint AtA, AtB;
        // Always oriented A -> B. Both directions use exactly this trunk.
        public Vector2[] Trunk;

        public Vector2[] Path(bool fromA)
        {
            var source = fromA ? AtA : AtB;
            var target = fromA ? AtB : AtA;
            var result = new List<Vector2>(source.OutputBranch.Length + Trunk.Length + target.InputBranch.Length);
            Append(result, source.OutputBranch, false);
            Append(result, Trunk, !fromA);
            Append(result, target.InputBranch, false);
            return result.ToArray();
        }
    }

    private enum Side { Right, Bottom, Left, Top }

    private sealed class Frame
    {
        public string Id;
        public float Left, Top, Right, Bottom;
        public Vector2 Center => new((Left + Right) / 2, (Top + Bottom) / 2);
        public float Span(Side side) => side == Side.Left || side == Side.Right ? Bottom - Top : Right - Left;
        public float Start(Side side) => side == Side.Left || side == Side.Right ? Top : Left;
        public Vector2 Point(Side side, float along) => side switch
        {
            Side.Right => new Vector2(Right, along), Side.Bottom => new Vector2(along, Bottom),
            Side.Left => new Vector2(Left, along), _ => new Vector2(along, Top),
        };
    }

    private sealed class Pair
    {
        public Connection Result;
        public Frame A, B;
        public Side SideA, SideB;
    }

    private readonly struct Contact
    {
        public readonly Pair Pair;
        public readonly bool AtA;
        public readonly float Preferred;
        public Contact(Pair pair, bool atA, float preferred) { Pair = pair; AtA = atA; Preferred = preferred; }
        public string Other => AtA ? Pair.B.Id : Pair.A.Id;
    }

    private static readonly Side[] Sides = { Side.Right, Side.Bottom, Side.Left, Side.Top };
    private const float Epsilon = 0.001f;

    /// <summary>
    /// Canonical ordinal pairs; duplicate edges are collapsed, self/missing/invalid
    /// endpoints are ignored. No caller-owned collection or frame is modified.
    /// </summary>
    public static Connection[] Build(IReadOnlyDictionary<string, Rect2> frames,
        IReadOnlyList<(string From, string To)> edges, float portSpacing = 32, bool preview = false)
    {
        if (frames == null || edges == null) return Array.Empty<Connection>();
        portSpacing = float.IsFinite(portSpacing) ? Math.Clamp(portSpacing, 2, 160) : 32;
        var boxes = new Dictionary<string, Frame>(StringComparer.Ordinal);
        foreach (var entry in frames.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var rect = entry.Value;
            if (entry.Key == null || !Finite(rect.Position) || !Finite(rect.Size)
                || rect.Size.X <= 0 || rect.Size.Y <= 0 || !Finite(rect.End)
                || rect.End.X <= rect.Position.X || rect.End.Y <= rect.Position.Y
                || Math.Abs(rect.Position.X) > 10000000 || Math.Abs(rect.Position.Y) > 10000000
                || rect.Size.X > 10000000 || rect.Size.Y > 10000000) continue;
            boxes[entry.Key] = new Frame { Id = entry.Key, Left = rect.Position.X, Top = rect.Position.Y,
                Right = rect.End.X, Bottom = rect.End.Y };
        }
        var pairs = new Dictionary<(string A, string B), Pair>();
        foreach (var (from, to) in edges)
        {
            if (from == null || to == null || from == to || !boxes.ContainsKey(from) || !boxes.ContainsKey(to)) continue;
            var forward = string.CompareOrdinal(from, to) < 0;
            var key = forward ? (from, to) : (to, from);
            if (!pairs.TryGetValue(key, out var pair))
            {
                pair = new Pair { A = boxes[key.Item1], B = boxes[key.Item2],
                    Result = new Connection { A = key.Item1, B = key.Item2 } };
                pairs.Add(key, pair);
            }
            if (forward) pair.Result.AToB = true; else pair.Result.BToA = true;
        }
        var requests = pairs.Values.OrderBy(pair => pair.A.Id, StringComparer.Ordinal)
            .ThenBy(pair => pair.B.Id, StringComparer.Ordinal).ToArray();
        if (requests.Length == 0) return Array.Empty<Connection>();
        var obstacles = boxes.Values.ToArray();
        if (preview)
        {
            // During a header drag the canvas needs immediate feedback. The full
            // bounded obstacle search runs after release; previews retain the same
            // ports/forks/shared-cubic contract and simply face the other frame.
            foreach (var pair in requests)
            {
                var delta = pair.B.Center - pair.A.Center;
                pair.SideA = Math.Abs(delta.X) > Math.Abs(delta.Y) * 0.7f
                    ? delta.X >= 0 ? Side.Right : Side.Left : delta.Y >= 0 ? Side.Bottom : Side.Top;
                pair.SideB = (Side)(((int)pair.SideA + 2) % 4);
            }
            AssignContacts(requests, obstacles, portSpacing);
            foreach (var pair in requests) pair.Result.Trunk = OriginalCurve(pair.Result.AtA, pair.Result.AtB);
            return requests.Select(pair => pair.Result).ToArray();
        }
        var sideUse = new Dictionary<(string, Side), int>();

        // First choose convenient sides by the actual curve cost, rather than by a
        // fixed header row. Equal scores have a stable ordinal/side enumeration tie.
        foreach (var pair in requests)
        {
            double bestCost = double.PositiveInfinity;
            foreach (var a in Sides)
                foreach (var b in Sides)
                {
                    var atA = MakeEndpoint(pair.A, a, Preferred(pair.A, pair.B, a), portSpacing, obstacles);
                    var atB = MakeEndpoint(pair.B, b, Preferred(pair.B, pair.A, b), portSpacing, obstacles);
                    var (_, cost) = Curve(atA, atB, pair, obstacles);
                    sideUse.TryGetValue((pair.A.Id, a), out var usedA);
                    sideUse.TryGetValue((pair.B.Id, b), out var usedB);
                    cost += (usedA + usedB) * portSpacing * 1.5;
                    if (cost < bestCost)
                    {
                        bestCost = cost; pair.SideA = a; pair.SideB = b;
                    }
                }
            Increment(sideUse, (pair.A.Id, pair.SideA)); Increment(sideUse, (pair.B.Id, pair.SideB));
        }
        AssignContacts(requests, obstacles, portSpacing);
        // Distributing several neighbor contacts can move a previously clear curve.
        // Repair only those pairs, at most twice; all alternatives remain single
        // cubics. Overlapping/manual geometry can still have inaccessible contacts.
        for (var pass = 0; pass < 2; pass++)
        {
            var changed = false;
            foreach (var pair in requests)
            {
                var current = Curve(pair.Result.AtA, pair.Result.AtB, pair, obstacles);
                if (current.Cost < 10000000) continue;
                var oldA = pair.SideA; var oldB = pair.SideB;
                var bestA = oldA; var bestB = oldB; var bestCost = current.Cost;
                foreach (var a in Sides)
                    foreach (var b in Sides)
                    {
                        if (a == oldA && b == oldB) continue;
                        pair.SideA = a; pair.SideB = b;
                        AssignContacts(requests, obstacles, portSpacing);
                        var cost = Curve(pair.Result.AtA, pair.Result.AtB, pair, obstacles).Cost;
                        if (cost < bestCost) { bestCost = cost; bestA = a; bestB = b; }
                    }
                pair.SideA = bestA; pair.SideB = bestB;
                AssignContacts(requests, obstacles, portSpacing);
                changed |= bestA != oldA || bestB != oldB;
            }
            if (!changed) break;
        }
        VisibilityDetours detours = null;
        var margin = Math.Max(96, portSpacing * 3);
        var envelope = new Frame { Left = obstacles.Min(box => box.Left) - margin,
            Top = obstacles.Min(box => box.Top) - margin, Right = obstacles.Max(box => box.Right) + margin,
            Bottom = obstacles.Max(box => box.Bottom) + margin };
        foreach (var pair in requests)
        {
            var a = pair.Result.AtA; var b = pair.Result.AtB;
            var curve = Curve(a, b, pair, obstacles);
            pair.Result.Trunk = curve.Points;
            var compactLength = Length(curve.Points) <= Math.Max(80, a.Junction.DistanceTo(b.Junction) * 1.6f);
            var localBounds = curve.Points.All(point => point.X >= envelope.Left && point.X <= envelope.Right
                && point.Y >= envelope.Top && point.Y <= envelope.Bottom);
            if (curve.Cost < 10000000 && compactLength && localBounds) continue;
            // Most pairs retain their original cubic. A long arch should not enlarge
            // the entire overview merely to clear a local intervening rectangle.
            detours ??= new VisibilityDetours(obstacles);
            var compact = detours.Route(a, b);
            if (compact != null) pair.Result.Trunk = compact;
        }
        return requests.Select(pair => pair.Result).ToArray();
    }

    private static void Increment(Dictionary<(string, Side), int> counts, (string, Side) key)
    {
        counts.TryGetValue(key, out var count); counts[key] = count + 1;
    }

    private static void AssignContacts(Pair[] pairs, Frame[] obstacles, float spacing)
    {
        var groups = new Dictionary<(string, Side), List<Contact>>();
        void Add(Pair pair, bool atA)
        {
            var frame = atA ? pair.A : pair.B; var other = atA ? pair.B : pair.A;
            var side = atA ? pair.SideA : pair.SideB;
            var key = (frame.Id, side);
            if (!groups.TryGetValue(key, out var contacts)) groups[key] = contacts = new List<Contact>();
            contacts.Add(new Contact(pair, atA, Preferred(frame, other, side)));
        }
        foreach (var pair in pairs) { Add(pair, true); Add(pair, false); }
        foreach (var (key, unsorted) in groups)
        {
            var contacts = unsorted.OrderBy(contact => contact.Preferred)
                .ThenBy(contact => contact.Other, StringComparer.Ordinal).ToArray();
            var first = contacts[0]; var frame = first.AtA ? first.Pair.A : first.Pair.B;
            var span = frame.Span(key.Item2);
            var margin = Math.Min(18, span * 0.1f);
            var separation = Math.Min(spacing, (span - 2 * margin) / (contacts.Length * 1.8f));
            var gap = Math.Min(separation + Math.Max(10, separation * 0.65f),
                (span - 2 * margin - separation) / Math.Max(1, contacts.Length - 1));
            var low = frame.Start(key.Item2) + margin + separation / 2;
            var high = frame.Start(key.Item2) + span - margin - separation / 2;
            var positions = new float[contacts.Length];
            for (var i = 0; i < positions.Length; i++)
                positions[i] = Math.Max(Math.Clamp(contacts[i].Preferred, low, high), i == 0 ? low : positions[i - 1] + gap);
            positions[^1] = Math.Min(positions[^1], high);
            for (var i = positions.Length - 2; i >= 0; i--) positions[i] = Math.Min(positions[i], positions[i + 1] - gap);
            for (var i = 0; i < positions.Length; i++)
            {
                var contact = contacts[i];
                var endpoint = MakeEndpoint(frame, key.Item2, positions[i], separation, obstacles);
                if (contact.AtA) contact.Pair.Result.AtA = endpoint; else contact.Pair.Result.AtB = endpoint;
            }
        }
    }

    private static float Preferred(Frame frame, Frame other, Side side)
    {
        var margin = Math.Min(frame.Span(side) * 0.2f, 42);
        var coordinate = side == Side.Left || side == Side.Right ? other.Center.Y : other.Center.X;
        return Math.Clamp(coordinate, frame.Start(side) + margin, frame.Start(side) + frame.Span(side) - margin);
    }

    private static Vector2 Normal(Side side) => side switch
    {
        Side.Right => Vector2.Right, Side.Bottom => Vector2.Down, Side.Left => Vector2.Left, _ => Vector2.Up,
    };

    private static Endpoint MakeEndpoint(Frame frame, Side side, float along, float spacing, Frame[] obstacles)
    {
        var tangent = side == Side.Left || side == Side.Right ? Vector2.Down : Vector2.Right;
        var normal = Normal(side);
        var center = frame.Point(side, along);
        var endpoint = new Endpoint { Input = center - tangent * (spacing / 2),
            Output = center + tangent * (spacing / 2), Outward = normal };
        float stub = Math.Clamp(spacing * 1.45f, 30, 90);
        // A narrow existing/manual corridor should shorten the fork, not force a
        // contact to jump to the opposite edge of the family.
        foreach (var box in obstacles)
        {
            if (box == frame) continue;
            var samples = new[] { endpoint.Input, center, endpoint.Output };
            foreach (var point in samples)
            {
                float distance = float.PositiveInfinity;
                if (normal.X != 0 && point.Y > box.Top - 1 && point.Y < box.Bottom + 1)
                    distance = normal.X > 0 ? box.Left - point.X : point.X - box.Right;
                if (normal.Y != 0 && point.X > box.Left - 1 && point.X < box.Right + 1)
                    distance = normal.Y > 0 ? box.Top - point.Y : point.Y - box.Bottom;
                if (distance >= 0) stub = Math.Min(stub, Math.Max(2, distance * 0.35f));
            }
        }
        endpoint.Junction = center + normal * stub;
        endpoint.OutputBranch = Bezier(endpoint.Output, endpoint.Output + normal * (stub * 0.55f),
            endpoint.Junction - normal * (stub * 0.55f), endpoint.Junction, 12, true);
        endpoint.InputBranch = Bezier(endpoint.Junction, endpoint.Junction - normal * (stub * 0.55f),
            endpoint.Input + normal * (stub * 0.55f), endpoint.Input, 12, true);
        return endpoint;
    }

    private static Vector2[] OriginalCurve(Endpoint a, Endpoint b)
    {
        var delta = b.Junction - a.Junction;
        return Bezier(a.Junction, a.Junction + a.Outward * Math.Max(54, Math.Abs(delta.Dot(a.Outward)) * 0.4f),
            b.Junction + b.Outward * Math.Max(54, Math.Abs(delta.Dot(b.Outward)) * 0.4f), b.Junction, 32);
    }

    private static (Vector2[] Points, double Cost) Curve(Endpoint a, Endpoint b, Pair pair,
        Frame[] boxes)
    {
        var delta = b.Junction - a.Junction;
        var distance = delta.Length();
        var baseA = Math.Max(54, Math.Abs(delta.Dot(a.Outward)) * 0.4f);
        var baseB = Math.Max(54, Math.Abs(delta.Dot(b.Outward)) * 0.4f);
        var shortBend = Math.Max(54, distance * 0.35f);
        var bends = new[] { (baseA, baseB), (Math.Max(24, baseA * 0.45f), Math.Max(24, baseB * 0.45f)),
            (12f, 12f), (shortBend, shortBend),
            (shortBend * 1.7f, shortBend * 1.7f), (shortBend * 3.1f, shortBend * 3.1f) };
        double bestCost = double.PositiveInfinity;
        Vector2[] best = null;
        foreach (var (bendA, bendB) in bends)
        {
            var controlsA = a.Junction + a.Outward * bendA;
            var controlsB = b.Junction + b.Outward * bendB;
            var points = Bezier(a.Junction, controlsA, controlsB, b.Junction, 32);
            var cost = Cost(points, a, b, pair, boxes);
            // Keep the original .4 bend when it is clear. A shorter candidate is
            // useful near a crowded corner, but should not flatten every trunk.
            cost += (Math.Max(0, baseA - bendA) + Math.Max(0, baseB - bendB)) * 0.5;
            if (cost < bestCost) { bestCost = cost; best = points; }
        }
        return (best, bestCost);
    }

    // Bounded fallback for a handful of long/blocked pairs. At most four corners
    // per frame; no grid growth, native engine calls, or route-dependent retries.
    private sealed class VisibilityDetours
    {
        private readonly Frame[] actual, inflated;
        private readonly Vector2[] corners;
        private readonly float[,] cornerDistances;
        private readonly float clearance;

        public VisibilityDetours(Frame[] boxes)
        {
            actual = boxes;
            clearance = 18;
            for (var i = 0; i < boxes.Length; i++)
                for (var j = i + 1; j < boxes.Length; j++)
                {
                    var a = boxes[i]; var b = boxes[j];
                    var gapX = Math.Max(a.Left - b.Right, b.Left - a.Right);
                    var gapY = Math.Max(a.Top - b.Bottom, b.Top - a.Bottom);
                    if (gapX > 0 && gapY < 0) clearance = Math.Min(clearance, Math.Max(0.5f, gapX * 0.2f));
                    if (gapY > 0 && gapX < 0) clearance = Math.Min(clearance, Math.Max(0.5f, gapY * 0.2f));
                }
            inflated = boxes.Select(box => new Frame { Left = box.Left - clearance, Top = box.Top - clearance,
                Right = box.Right + clearance, Bottom = box.Bottom + clearance }).ToArray();
            corners = inflated.SelectMany(box => new[] { new Vector2(box.Left, box.Top), new Vector2(box.Right, box.Top),
                new Vector2(box.Right, box.Bottom), new Vector2(box.Left, box.Bottom) }).Distinct()
                .OrderBy(point => point.X).ThenBy(point => point.Y).ToArray();
            cornerDistances = new float[corners.Length, corners.Length];
            for (var i = 0; i < corners.Length; i++)
                for (var j = 0; j < i; j++)
                    cornerDistances[i, j] = cornerDistances[j, i] = Clear(corners[i], corners[j], inflated)
                        ? corners[i].DistanceTo(corners[j]) : float.PositiveInfinity;
        }

        public Vector2[] Route(Endpoint a, Endpoint b)
        {
            var exitA = Exit(a); var exitB = Exit(b);
            if (!Clear(a.Junction, exitA, actual) || !Clear(exitB, b.Junction, actual)) return null;
            var points = new[] { exitA, exitB }.Concat(corners).ToArray();
            var weights = new float[points.Length, points.Length];
            for (var i = 0; i < points.Length; i++)
                for (var j = 0; j < i; j++)
                    weights[i, j] = weights[j, i] = i >= 2 && j >= 2 ? cornerDistances[i - 2, j - 2]
                        : Clear(points[i], points[j], inflated) ? points[i].DistanceTo(points[j]) : float.PositiveInfinity;
            var distances = new double[points.Length]; Array.Fill(distances, double.PositiveInfinity);
            var previous = new int[points.Length]; Array.Fill(previous, -1);
            var visited = new bool[points.Length]; distances[0] = 0;
            for (var step = 0; step < points.Length; step++)
            {
                var current = -1;
                for (var i = 0; i < points.Length; i++)
                    if (!visited[i] && (current < 0 || distances[i] < distances[current])) current = i;
                if (current < 0 || double.IsPositiveInfinity(distances[current])) return null;
                if (current == 1) break;
                visited[current] = true;
                for (var next = 0; next < points.Length; next++)
                {
                    var candidate = distances[current] + weights[current, next];
                    if (visited[next] || candidate >= distances[next] - 0.0001) continue;
                    distances[next] = candidate; previous[next] = current;
                }
            }
            if (previous[1] < 0) return null;
            var indices = new List<int>();
            for (var at = 1; at >= 0; at = previous[at]) indices.Add(at);
            indices.Reverse();
            var waypoints = new List<Vector2> { a.Junction };
            Append(waypoints, indices.Select(index => points[index]).ToArray(), false);
            Append(waypoints, new[] { b.Junction }, false);
            // The fillet may cut inside an inflated corner. Check actual rectangles
            // and reduce its trim, rather than drawing an unverified rounded path.
            var trim = Math.Min(40, clearance * 1.6f);
            for (var attempt = 0; attempt < 5; attempt++, trim *= 0.5f)
            {
                var rounded = Round(waypoints, trim);
                if (actual.All(box => InsideLength(rounded, box) <= Epsilon)) return rounded;
            }
            return null;
        }

        private Vector2 Exit(Endpoint endpoint)
        {
            var point = endpoint.Junction; var normal = endpoint.Outward;
            float distance = 20;
            foreach (var box in inflated)
            {
                float available = float.PositiveInfinity;
                if (normal.X != 0 && point.Y > box.Top && point.Y < box.Bottom)
                    available = normal.X > 0 ? box.Left - point.X : point.X - box.Right;
                if (normal.Y != 0 && point.X > box.Left && point.X < box.Right)
                    available = normal.Y > 0 ? box.Top - point.Y : point.Y - box.Bottom;
                if (available >= 0) distance = Math.Min(distance, Math.Max(0.25f, available * 0.35f));
            }
            return point + normal * distance;
        }

        private static bool Clear(Vector2 a, Vector2 b, Frame[] obstacles) =>
            obstacles.All(box => InsideSegment(a, b, box) <= Epsilon);

        private static Vector2[] Round(List<Vector2> waypoints, float trim)
        {
            var rounded = new List<Vector2> { waypoints[0] };
            for (var i = 1; i < waypoints.Count - 1; i++)
            {
                var corner = waypoints[i];
                var incoming = corner - waypoints[i - 1]; var outgoing = waypoints[i + 1] - corner;
                var cut = Math.Min(trim, Math.Min(incoming.Length(), outgoing.Length()) * 0.35f);
                var before = corner - incoming.Normalized() * cut;
                var after = corner + outgoing.Normalized() * cut;
                Append(rounded, new[] { before }, false);
                for (var sample = 1; sample <= 8; sample++)
                {
                    var t = sample / 8f; var s = 1 - t;
                    Append(rounded, new[] { s * s * before + 2 * s * t * corner + t * t * after }, false);
                }
            }
            Append(rounded, new[] { waypoints[^1] }, false);
            // Preserve the >=33-sample contract without changing tangent direction
            // on the initial/final outward stubs or any of the verified segments.
            var subdivisions = Math.Max(1, (int)Math.Ceiling(32.0 / (rounded.Count - 1)));
            var result = new List<Vector2> { rounded[0] };
            for (var i = 1; i < rounded.Count; i++)
                for (var part = 1; part <= subdivisions; part++)
                    result.Add(rounded[i - 1].Lerp(rounded[i], part / (float)subdivisions));
            result[0] = waypoints[0]; result[^1] = waypoints[^1];
            return result.ToArray();
        }
    }

    private static double Cost(Vector2[] trunk, Endpoint a, Endpoint b, Pair pair, Frame[] boxes)
    {
        double cost = Length(trunk) + Length(a.OutputBranch) + Length(b.InputBranch);
        foreach (var box in boxes)
        {
            // The trunk must stay outside its two owner frames as well.
            var trunkInside = InsideLength(trunk, box);
            if (trunkInside > Epsilon) cost += 10000000 + trunkInside * 10000;
            if (box != pair.A)
            {
                var inside = InsideLength(a.InputBranch, box) + InsideLength(a.OutputBranch, box);
                if (inside > Epsilon) cost += 10000000 + inside * 10000;
            }
            if (box != pair.B)
            {
                var inside = InsideLength(b.InputBranch, box) + InsideLength(b.OutputBranch, box);
                if (inside > Epsilon) cost += 10000000 + inside * 10000;
            }
        }
        return cost;
    }

    private static float Length(Vector2[] points)
    {
        float length = 0;
        for (var i = 1; i < points.Length; i++) length += (points[i] - points[i - 1]).Length();
        return length;
    }

    private static float InsideLength(Vector2[] points, Frame box)
    {
        float total = 0;
        for (var i = 1; i < points.Length; i++) total += InsideSegment(points[i - 1], points[i], box);
        return total;
    }

    private static float InsideSegment(Vector2 a, Vector2 b, Frame box)
    {
        var delta = b - a;
        double low = 0, high = 1;
        bool Clip(float start, float change, float min, float max)
        {
            if (Math.Abs(change) < Epsilon) return start > min + Epsilon && start < max - Epsilon;
            double first = (min + Epsilon - start) / change, last = (max - Epsilon - start) / change;
            if (first > last) (first, last) = (last, first);
            low = Math.Max(low, first); high = Math.Min(high, last);
            return low < high;
        }
        return Clip(a.X, delta.X, box.Left, box.Right) && Clip(a.Y, delta.Y, box.Top, box.Bottom)
            && low < high ? delta.Length() * (float)(high - low) : 0;
    }

    private static Vector2[] Bezier(Vector2 start, Vector2 controlA, Vector2 controlB, Vector2 end, int steps,
        bool endpointTangents = false)
    {
        var points = new Vector2[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var t = endpointTangents && i == 1 ? 0.002f : endpointTangents && i == steps - 1 ? 0.998f : i / (float)steps;
            var s = 1 - t;
            points[i] = s * s * s * start + 3 * s * s * t * controlA + 3 * s * t * t * controlB + t * t * t * end;
        }
        points[0] = start; points[^1] = end;
        return points;
    }

    private static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static void Append(List<Vector2> destination, Vector2[] points, bool reverse)
    {
        for (var i = 0; i < points.Length; i++)
        {
            var point = points[reverse ? points.Length - 1 - i : i];
            if (destination.Count == 0 || destination[^1] != point) destination.Add(point);
        }
    }
}
#endif
