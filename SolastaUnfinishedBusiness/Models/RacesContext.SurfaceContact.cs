using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine;
using static GraphicsCharacterDefinitions;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class RacesContext
{
    private static readonly SemaphoreSlim SurfaceContactWorkers = new(2, 2);
    private const string PreviewWardrobeContactKeyPrefix = "wardrobe-preview:";

    private static int[] SurfaceTriangles(Mesh mesh, SkinnedMeshRenderer renderer, bool skin) =>
        ReadSurfaceTriangles(mesh, SurfaceSubMeshes(mesh, renderer, skin));

    private static int[] SurfaceSubMeshes(Mesh mesh, SkinnedMeshRenderer renderer, bool skin)
    {
        var materials = renderer.sharedMaterials;
        return Enumerable.Range(0, Math.Min(mesh.subMeshCount, materials.Length))
            .Where(slot => IsJointSkinMaterial(materials[slot]) == skin && materials[slot] &&
                           materials[slot].renderQueue < (int)UnityEngine.Rendering.RenderQueue.Transparent)
            .ToArray();
    }

    private static int[] ReadSurfaceTriangles(Mesh mesh, int[] selected)
    {
        if (selected.Length == 0) return [];
        if (selected.Length == mesh.subMeshCount) return ReadBodyShapeRest(mesh).Triangles;
        return ReadNativeRestMesh(mesh, readable => selected
            .Where(slot => readable.GetTopology(slot) == MeshTopology.Triangles)
            .SelectMany(slot => readable.GetTriangles(slot)).ToArray());
    }

    private static bool SharesDetailLevel(LOD[] levels, SkinnedMeshRenderer first, SkinnedMeshRenderer second)
    {
        var hasFirst = false;
        var hasSecond = false;
        foreach (var level in levels)
        {
            var containsFirst = level.renderers.Contains(first);
            var containsSecond = level.renderers.Contains(second);
            if (containsFirst && containsSecond) return true;
            hasFirst |= containsFirst;
            hasSecond |= containsSecond;
        }
        return !hasFirst || !hasSecond;
    }

    private sealed class ContactSurface
    {
        private const float CellSize = .032f;
        private const float CrossingCellSize = .016f;
        private readonly Dictionary<Vector3Int, List<int>> _cells = [];
        private readonly Stack<List<int>> _availableCells = new();
        private Triangle[] _triangles = [];
        private int _triangleCount;
        private float _reach;
        private Lazy<Dictionary<Vector3Int, List<int>>> _crossingCells;

        private readonly struct Triangle
        {
            internal readonly Vector3 Origin, First, Second, Normal, Minimum, Maximum;
            internal readonly float FirstSquared, SecondSquared, Product, Determinant, EdgeTolerance;
            internal readonly Vector3Int Vertices;

            internal Triangle(Vector3 origin, Vector3 first, Vector3 second, Vector3 normal,
                Vector3 minimum, Vector3 maximum, Vector3Int vertices)
            {
                Origin = origin;
                First = first;
                Second = second;
                Normal = normal;
                Minimum = minimum;
                Maximum = maximum;
                Vertices = vertices;
                FirstSquared = first.sqrMagnitude;
                SecondSquared = second.sqrMagnitude;
                Product = Vector3.Dot(first, second);
                Determinant = FirstSquared * SecondSquared - Product * Product;
                EdgeTolerance = Determinant * .00001f;
            }

            internal bool Contains(Vector3 offset, out float u, out float v)
            {
                var alongFirst = Vector3.Dot(First, offset);
                var alongSecond = Vector3.Dot(Second, offset);
                u = alongFirst * SecondSquared - alongSecond * Product;
                v = alongSecond * FirstSquared - alongFirst * Product;
                return u >= -EdgeTolerance && v >= -EdgeTolerance && u + v <= Determinant + EdgeTolerance;
            }
        }

        internal ContactSurface(Vector3[] points, int[] indices, float reach, Bounds? region = null)
        {
            _crossingCells = new Lazy<Dictionary<Vector3Int, List<int>>>(BuildCrossingCells);
            Rebuild(points, indices, reach, region);
        }

        internal void Rebuild(Vector3[] points, int[] indices, float reach, Bounds? region,
            CancellationToken cancellation = default)
        {
            foreach (var cell in _cells.Values)
            {
                cell.Clear();
                _availableCells.Push(cell);
            }
            _cells.Clear();
            _triangleCount = 0;
            if (_crossingCells.IsValueCreated)
                _crossingCells = new Lazy<Dictionary<Vector3Int, List<int>>>(BuildCrossingCells);
            _reach = reach;
            var margin = Vector3.one * reach;
            for (var index = 0; index < indices.Length; index += 3)
            {
                if ((index & 255) == 0) cancellation.ThrowIfCancellationRequested();
                var a = points[indices[index]];
                var b = points[indices[index + 1]];
                var c = points[indices[index + 2]];
                var triangleMinimum = Vector3.Min(a, Vector3.Min(b, c));
                var triangleMaximum = Vector3.Max(a, Vector3.Max(b, c));
                var minimum = triangleMinimum - margin;
                var maximum = triangleMaximum + margin;
                if (region is { } bounds)
                {
                    minimum = Vector3.Max(minimum, bounds.min);
                    maximum = Vector3.Min(maximum, bounds.max);
                    if (minimum.x > maximum.x || minimum.y > maximum.y || minimum.z > maximum.z) continue;
                }
                var first = b - a;
                var second = c - a;
                var cross = Vector3.Cross(first, second);
                var area = cross.magnitude;
                if (area < 1e-9f) continue;
                var low = Cell(minimum);
                var high = Cell(maximum);
                var ordinal = _triangleCount++;
                if (ordinal == _triangles.Length) Array.Resize(ref _triangles, Math.Max(16, ordinal * 2));
                // Barycentric edge tolerance also permits a small extension past these bounds.
                var padding = Vector3.one * (1e-6f + (first.magnitude + second.magnitude) * .000025f);
                _triangles[ordinal] = new Triangle(a, first, second, cross / area,
                    triangleMinimum - padding, triangleMaximum + padding,
                    new Vector3Int(indices[index], indices[index + 1], indices[index + 2]));
                for (var x = low.x; x <= high.x; x++)
                for (var y = low.y; y <= high.y; y++)
                for (var z = low.z; z <= high.z; z++)
                {
                    var key = new Vector3Int(x, y, z);
                    if (!_cells.TryGetValue(key, out var triangles))
                    {
                        triangles = _availableCells.Count != 0 ? _availableCells.Pop() : [];
                        _cells.Add(key, triangles);
                    }
                    triangles.Add(ordinal);
                }
            }
        }

        private static Vector3Int Cell(Vector3 point) => Vector3Int.FloorToInt(point / CellSize);
        private static Vector3Int CrossingCell(Vector3 point) => Vector3Int.FloorToInt(point / CrossingCellSize);

        private Dictionary<Vector3Int, List<int>> BuildCrossingCells()
        {
            // Projection searches include a margin. Intersection searches only
            // need cells occupied by the actual triangles.
            var cells = new Dictionary<Vector3Int, List<int>>();
            for (var index = 0; index < _triangleCount; index++)
            {
                ref readonly var triangle = ref _triangles[index];
                var low = CrossingCell(triangle.Minimum);
                var high = CrossingCell(triangle.Maximum);
                for (var x = low.x; x <= high.x; x++)
                for (var y = low.y; y <= high.y; y++)
                for (var z = low.z; z <= high.z; z++)
                {
                    var key = new Vector3Int(x, y, z);
                    if (!cells.TryGetValue(key, out var triangles)) cells.Add(key, triangles = []);
                    triangles.Add(index);
                }
            }
            return cells;
        }

        internal bool Near(Vector3 point) => _cells.ContainsKey(Cell(point));
        internal bool IsEmpty => _cells.Count == 0;

        internal bool Project(Vector3 point, Vector3 direction, out float depth, out Vector3 normal) =>
            ProjectSurface(point, direction, 0f, false, out depth, out normal, out _);

        internal bool ProjectOutermost(Vector3 point, Vector3 direction, float reach, out float depth) =>
            ProjectOutermost(point, direction, reach, out depth, out _);

        internal bool ProjectOutermost(Vector3 point, Vector3 direction, float reach, out float depth, out Vector3 normal) =>
            ProjectSurface(point, direction, reach, false, out depth, out normal, out _);

        internal bool ProjectAnchor(Vector3 point, Vector3 direction, out float depth,
            out (Vector3Int Vertices, Vector3 Barycentric) anchor) =>
            ProjectSurface(point, direction, 0f, true, out depth, out _, out anchor);

        internal bool ProjectBehind(Vector3 point, Vector3 direction, float firstDepth, float reach,
            bool entering, out float depth) =>
            ProjectSurface(point, direction, reach, false, out depth, out _, out _,
                minimumDepth: firstDepth + .00015f, inwardFacing: !entering);

        private bool ProjectSurface(Vector3 point, Vector3 direction, float outermostReach, bool includeAnchor, out float depth,
            out Vector3 normal, out (Vector3Int Vertices, Vector3 Barycentric) anchor,
            float minimumDepth = float.NegativeInfinity, bool inwardFacing = false)
        {
            var outermost = outermostReach > 0f;
            depth = outermost ? Mathf.Min(outermostReach, _reach) : _reach;
            normal = Vector3.zero;
            anchor = default;
            if (!_cells.TryGetValue(Cell(point), out var candidates)) return false;
            var useDirection = direction.sqrMagnitude > 0f;
            var extent = Vector3.one * (outermost ? outermostReach : _reach);
            if (useDirection)
                extent = new Vector3(Mathf.Abs(direction.x) * extent.x, Mathf.Abs(direction.y) * extent.y,
                    Mathf.Abs(direction.z) * extent.z);
            var lower = point - extent;
            var upper = point + extent;
            foreach (var index in candidates)
            {
                ref readonly var triangle = ref _triangles[index];
                if (triangle.Determinant <= 0f || triangle.Minimum.x > upper.x || triangle.Maximum.x < lower.x ||
                    triangle.Minimum.y > upper.y || triangle.Maximum.y < lower.y ||
                    triangle.Minimum.z > upper.z || triangle.Maximum.z < lower.z) continue;
                var ray = useDirection ? direction : triangle.Normal;
                var alignment = Vector3.Dot(triangle.Normal, ray);
                if ((inwardFacing ? -alignment : alignment) < (outermost ? .35f : .55f)) continue;
                var offset = point - triangle.Origin;
                var distance = Vector3.Dot(offset, triangle.Normal) / alignment;
                if (distance < minimumDepth) continue;
                if (outermost ? distance < -outermostReach || distance >= depth : Mathf.Abs(distance) >= Mathf.Abs(depth))
                    continue;
                if (!triangle.Contains(offset - ray * distance, out var u, out var v)) continue;
                var determinant = triangle.Determinant;
                depth = distance;
                normal = triangle.Normal;
                if (!includeAnchor) continue;
                var first = Mathf.Clamp01(u / determinant);
                var second = Mathf.Clamp(v / determinant, 0f, 1f - first);
                anchor = (triangle.Vertices, new Vector3(1f - first - second, first, second));
            }
            return normal != Vector3.zero;
        }

        internal float MeasureCrossings(Vector3 a, Vector3 b, Vector3 c, HashSet<int> visited,
            Func<Vector3, bool> include)
        {
            var minimum = Vector3.Min(a, Vector3.Min(b, c));
            var maximum = Vector3.Max(a, Vector3.Max(b, c));
            var first = b - a;
            var second = c - a;
            var cross = Vector3.Cross(first, second);
            var area = cross.magnitude;
            if (area < 1e-9f) return 0f;

            var plane = new Triangle(a, first, second, cross / area, minimum, maximum, default);
            var cells = _crossingCells.Value;
            var low = CrossingCell(minimum);
            var high = CrossingCell(maximum);
            var measured = 0f;
            visited.Clear();
            for (var x = low.x; x <= high.x; x++)
            for (var y = low.y; y <= high.y; y++)
            for (var z = low.z; z <= high.z; z++)
            {
                if (!cells.TryGetValue(new Vector3Int(x, y, z), out var candidates)) continue;
                foreach (var index in candidates)
                {
                    ref readonly var skin = ref _triangles[index];
                    if (skin.Maximum.x < minimum.x || skin.Maximum.y < minimum.y || skin.Maximum.z < minimum.z ||
                        skin.Minimum.x > maximum.x || skin.Minimum.y > maximum.y || skin.Minimum.z > maximum.z ||
                        !visited.Add(index)) continue;
                    var axis = Vector3.Cross(plane.Normal, skin.Normal);
                    if (axis.sqrMagnitude < 1e-8f) continue;
                    axis.Normalize();
                    var start = Vector3.zero;
                    var end = Vector3.zero;
                    var lowPoint = float.PositiveInfinity;
                    var highPoint = float.NegativeInfinity;
                    var skinB = skin.Origin + skin.First;
                    var skinC = skin.Origin + skin.Second;
                    AddHit(a, b, skin);
                    AddHit(b, c, skin);
                    AddHit(c, a, skin);
                    AddHit(skin.Origin, skinB, plane);
                    AddHit(skinB, skinC, plane);
                    AddHit(skinC, skin.Origin, plane);
                    var length = highPoint - lowPoint;
                    if (length >= .00002f && include((start + end) * .5f)) measured += length;

                    void AddHit(Vector3 from, Vector3 to, in Triangle target)
                    {
                        var delta = to - from;
                        var slope = Vector3.Dot(delta, target.Normal);
                        if (Mathf.Abs(slope) <= 1e-8f) return;
                        var fromOrigin = from - target.Origin;
                        var t = -Vector3.Dot(fromOrigin, target.Normal) / slope;
                        if (t is < -1e-6f or > 1.000001f ||
                            !target.Contains(fromOrigin + t * delta, out _, out _)) return;
                        var point = from + t * delta;
                        var along = Vector3.Dot(point, axis);
                        if (along < lowPoint)
                        {
                            lowPoint = along;
                            start = point;
                        }
                        if (along <= highPoint) return;
                        highPoint = along;
                        end = point;
                    }
                }
            }
            return measured;
        }
    }

    private const float WardrobeClearance = .0008f;
    private const float WardrobeReach = .024f;
    private const float EquipmentContactReach = .032f;

    private static IEnumerable<SkinnedMeshRenderer> CharacterModelArmorRenderers(GraphicsCharacter graphics) =>
        (graphics.ArmorSkinnedMeshRenderersPerBodySlot ?? [])
        .Where(slot => slot != null)
        .SelectMany(slot => slot)
        .Where(renderer => renderer && renderer.sharedMesh &&
                           EquipmentSubMeshes(renderer.sharedMesh, renderer).Length != 0)
        .Distinct();

    private static int[] EquipmentSubMeshes(Mesh mesh, SkinnedMeshRenderer renderer)
    {
        var materials = renderer.sharedMaterials;
        return Enumerable.Range(0, Math.Min(mesh.subMeshCount, materials.Length))
            .Where(slot => materials[slot] is { } material && material && material.shader &&
                           (material.shader.name == "Custom/CharacterArmor" ||
                            !IsJointSkinMaterial(material) && material.renderQueue < (int)UnityEngine.Rendering.RenderQueue.Transparent))
            .ToArray();
    }

    private static string EquipmentDetailFamily(SkinnedMeshRenderer renderer)
    {
        var name = renderer.name;
        var suffix = name.LastIndexOf("_LOD", StringComparison.Ordinal);
        return suffix > 0 && int.TryParse(name.Substring(suffix + 4), out _) ? name.Substring(0, suffix) : name;
    }

    private sealed class EquipmentSurface
    {
        internal readonly Vector3[] Points;
        internal readonly int[] Triangles;
        internal readonly Bounds Bounds;
        private ContactSurface _projection;
        internal ContactSurface Projection => _projection ??= new ContactSurface(Points, Triangles, EquipmentContactReach);

        internal EquipmentSurface(Vector3[] points, int[] triangles)
        {
            Points = points;
            Triangles = triangles;
            if (triangles.Length == 0) return;
            var bounds = new Bounds(points[triangles[0]], Vector3.zero);
            foreach (var index in triangles) bounds.Encapsulate(points[index]);
            Bounds = bounds;
        }

        internal bool IsNear(EquipmentSurface other)
        {
            var bounds = Bounds;
            bounds.Expand(EquipmentContactReach * 2f);
            return bounds.Intersects(other.Bounds);
        }

        internal IEnumerable<EquipmentSurface> Panels(int[] welded)
        {
            // Joining UV seams recovers the individual pieces of a garment, even
            // when the body, overlay and metal fasteners share a material slot.
            var parents = Enumerable.Range(0, Triangles.Length / 3).ToArray();
            var owners = new Dictionary<(int, int), int>();
            for (var face = 0; face < parents.Length; face++)
            {
                var start = face * 3;
                var a = welded[Triangles[start]];
                var b = welded[Triangles[start + 1]];
                var c = welded[Triangles[start + 2]];
                Join(a, b, face);
                Join(b, c, face);
                Join(c, a, face);
            }
            var panels = new Dictionary<int, List<int>>();
            for (var face = 0; face < parents.Length; face++)
            {
                var owner = Root(face);
                if (!panels.TryGetValue(owner, out var faces)) panels.Add(owner, faces = []);
                faces.Add(Triangles[face * 3]);
                faces.Add(Triangles[face * 3 + 1]);
                faces.Add(Triangles[face * 3 + 2]);
            }
            return panels.Values.Where(panel => panel.Count >= 9)
                .Select(panel => new EquipmentSurface(Points, panel.ToArray()));

            int Root(int face)
            {
                while (parents[face] != face)
                {
                    parents[face] = parents[parents[face]];
                    face = parents[face];
                }
                return face;
            }

            void Join(int first, int last, int face)
            {
                if (first == last) return;
                var edge = first < last ? (first, last) : (last, first);
                if (owners.TryGetValue(edge, out var other)) parents[Root(face)] = Root(other);
                else owners.Add(edge, face);
            }
        }
    }

    private static int[] EquipmentWelds(Vector3[] points)
    {
        var representatives = new Dictionary<Vector3Int, int>();
        var maps = new int[points.Length];
        for (var index = 0; index < points.Length; index++)
        {
            var point = Vector3Int.RoundToInt(points[index] * 10000f);
            if (!representatives.TryGetValue(point, out var first)) representatives.Add(point, first = index);
            maps[index] = first;
        }
        return maps;
    }

    private static bool[] WardrobeHeadBones(SkinnedMeshRenderer renderer)
    {
        var bones = renderer.bones.Select(IsHeadArticulation).ToArray();
        return bones.Contains(true) ? bones : null;

        static bool IsHeadArticulation(Transform bone)
        {
            for (var current = bone; current; current = current.parent)
                if (current.name is "Bip001 Head" or "Bip001 Jaw") return true;
            return false;
        }
    }

    private static float[] WardrobeSkinMobility(Mesh mesh, bool[] headBones)
    {
        if (headBones == null) return null;
        var weights = mesh.boneWeights;
        if (weights.Length != mesh.vertexCount) return null;
        var count = mesh.bindposes.Length;
        if (headBones.Length < count) Array.Resize(ref headBones, count);
        // Keep fully head-driven skin in its authored shape and taper the
        // correction through the neck vertices shared with the torso.
        return weights.Select(weight => Mathf.SmoothStep(0f, 1f,
            BodyShapeBodyWeight(weight, headBones, out _))).ToArray();
    }

    private static float[] WeldWardrobeSkinMobility(float[] mobility, int[] welds, int vertexCount)
    {
        if (mobility == null) return null;
        var result = (float[])mobility.Clone();
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            var first = welds[vertex];
            result[first] = Mathf.Min(result[first], mobility[vertex]);
        }
        return result;
    }

    private static bool HasWardrobeSkinContact(float[] mobility, int a, int b, int c) =>
        mobility == null || mobility[a] > 0f || mobility[b] > 0f || mobility[c] > 0f;

    private static (int Covered, int Overlapping, int Near) EquipmentDepth(
        EquipmentSurface exterior, EquipmentSurface lining, float[] offset = null, float clearance = WardrobeClearance,
        CancellationToken cancellation = default, bool skin = false, bool requireIntersection = false,
        float[] skinMobility = null)
    {
        if (!exterior.IsNear(lining)) return default;
        var covered = 0;
        var overlapping = 0;
        var near = 0;
        var triangles = lining.Triangles;
        var points = lining.Points;
        var projection = exterior.Projection;
        var nearby = exterior.Bounds;
        nearby.Expand(EquipmentContactReach * 2f + .00002f);
        for (var face = 0; face < triangles.Length; face += 3)
        {
            if (face % 768 == 0) cancellation.ThrowIfCancellationRequested();
            var a = triangles[face];
            var b = triangles[face + 1];
            var c = triangles[face + 2];
            if (!HasWardrobeSkinContact(skinMobility, a, b, c)) continue;
            var first = points[a];
            var second = points[b];
            var third = points[c];
            var normal = Vector3.Cross(second - first, third - first).normalized;
            if (normal == Vector3.zero) continue;
            var middle = (first + second + third) / 3f;
            var center = Depth(middle, normal);
            var firstDepth = Depth(Vector3.Lerp(first, middle, .24f), normal);
            var secondDepth = Depth(Vector3.Lerp(second, middle, .24f), normal);
            var thirdDepth = Depth(Vector3.Lerp(third, middle, .24f), normal);
            var inner = (firstDepth < -.0002f ? 1 : 0) + (secondDepth < -.0002f ? 1 : 0) +
                        (thirdDepth < -.0002f ? 1 : 0);
            if (!float.IsNaN(center) || !float.IsNaN(firstDepth) || !float.IsNaN(secondDepth) ||
                !float.IsNaN(thirdDepth)) overlapping++;
            if (center < -.0002f || inner >= 2) covered++;
            var penetration = Mathf.Max(Mathf.Max(OrBelow(firstDepth), OrBelow(secondDepth)),
                Mathf.Max(OrBelow(thirdDepth), OrBelow(center)));
            if (penetration <= (requireIntersection ? .0005f : -clearance)) continue;
            near++;
            if (offset == null) continue;
            // Sample the face as well as its corners so coarse LOD triangles
            // cannot cut through the cover with all of their vertices inside.
            var amount = Mathf.Min(EquipmentContactReach, penetration + clearance);
            offset[a] = Mathf.Max(offset[a], amount);
            offset[b] = Mathf.Max(offset[b], amount);
            offset[c] = Mathf.Max(offset[c], amount);
        }
        return (covered, overlapping, near);

        float Depth(Vector3 point, Vector3 normal)
        {
            if (!nearby.Contains(point)) return float.NaN;
            if (!skin) return projection.Project(point, normal, out var depth, out _) ? depth : float.NaN;
            // A coarsened neck cut can cross an oblique shoulder plate.
            // Measure through the shell even where the two face normals diverge.
            if (projection.ProjectOutermost(point, normal, EquipmentContactReach, out var outer)) return outer;
            if (!projection.Project(point, Vector3.zero, out outer, out var coverNormal)) return float.NaN;
            var alignment = Vector3.Dot(coverNormal, normal);
            return alignment >= .20f && Mathf.Abs(outer) <= .014f ? outer / alignment : float.NaN;
        }
        static float OrBelow(float value) => float.IsNaN(value) ? float.NegativeInfinity : value;
    }

    private static Vector3[] FitCoveredEquipment(EquipmentPose pose, EquipmentSurface target, float[] offsets,
        CancellationToken cancellation, float[] skinMobility = null)
    {
        var welded = pose.Welds;
        var normals = new Vector3[target.Points.Length];
        for (var face = 0; face < target.Triangles.Length; face += 3)
        {
            var a = target.Triangles[face];
            var b = target.Triangles[face + 1];
            var c = target.Triangles[face + 2];
            var normal = Vector3.Cross(target.Points[b] - target.Points[a], target.Points[c] - target.Points[a]);
            normals[welded[a]] += normal;
            normals[welded[b]] += normal;
            normals[welded[c]] += normal;
        }
        for (var index = 0; index < offsets.Length; index++)
            offsets[welded[index]] = Mathf.Max(offsets[welded[index]], offsets[index]);
        var eased = (float[])offsets.Clone();
        foreach (var (first, last) in BodyShapeEdges(target.Triangles, welded).Keys)
        {
            var falloff = Vector3.Distance(target.Points[first], target.Points[last]) * .8f;
            eased[first] = Mathf.Max(eased[first], offsets[last] - falloff);
            eased[last] = Mathf.Max(eased[last], offsets[first] - falloff);
        }
        var displacement = new Vector3[target.Points.Length];
        var mobility = WeldWardrobeSkinMobility(skinMobility, welded, displacement.Length);
        for (var index = 0; index < displacement.Length; index++)
            if (index == welded[index] && eased[index] > 0f)
                displacement[index] = -normals[index].normalized * (eased[index] * (mobility?[index] ?? 1f));
        // A tight fold or a buckle can have edges much shorter than the
        // clearance. Keep its faces oriented before rebasing to the skin.
        LimitSurfaceOffsets(target.Points, target.Triangles, welded, displacement, Matrix4x4.identity,
            preserveShape: false, cancellation: cancellation);
        Vector3[] result = null;
        for (var index = 0; index < displacement.Length; index++)
        {
            var shift = displacement[welded[index]];
            if (shift == Vector3.zero) continue;
            var offset = pose.ToRestDirection(index, -shift);
            if (!BodyShapeFinite(offset) || offset == Vector3.zero) continue;
            result ??= new Vector3[displacement.Length];
            result[index] = Vector3.ClampMagnitude(offset, EquipmentContactReach);
        }
        return result;
    }

    private sealed class EquipmentContactWork(
        Task<Vector3[][]> result, CancellationTokenSource cancellation,
        (CharacterModelSkin Skin, string Key)[] targets)
    {
        internal readonly Task<Vector3[][]> Result = result;
        internal readonly CancellationTokenSource Cancellation = cancellation;
        internal readonly (CharacterModelSkin Skin, string Key)[] Targets = targets;
        internal int Published;
    }

    private static Vector3[][] FitEquipmentContact(
        (EquipmentPose Pose, EquipmentSurface Surface, int[] Covers, int ArmorSource, int Slot, bool ClothShell, bool CanReplace,
            float[] SkinMobility)[] inputs,
        int armorCount, bool useBindPose,
        CancellationToken cancellation)
    {
        var offsets = new Vector3[inputs.Length][];
        var covers = new EquipmentSurface[armorCount];
        const float liningClearance = .007f;
        const float skinClearance = .008f;
        const float clothClearance = .016f;
        // Resolve each lining against the original wardrobe so extraction order
        // cannot change which part serves as its exterior.
        for (var index = 0; index < armorCount; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var (pose, surface, neighbors, _, slot, cloth, canReplace, _) = inputs[index];
            if (canReplace)
            {
                var panels = surface.Panels(pose.Welds).ToArray();
                var liningOffsets = new float[surface.Points.Length];
                var forward = new float[liningOffsets.Length];
                var backward = new float[liningOffsets.Length];
                var fit = false;
                for (var firstIndex = 0; firstIndex < panels.Length; firstIndex++)
                for (var secondIndex = firstIndex + 1; secondIndex < panels.Length; secondIndex++)
                {
                    var first = panels[firstIndex];
                    var second = panels[secondIndex];
                    if (!first.IsNear(second)) continue;
                    Array.Clear(forward, 0, forward.Length);
                    Array.Clear(backward, 0, backward.Length);
                    var coverage = EquipmentDepth(first, second, forward, liningClearance, cancellation,
                        requireIntersection: useBindPose);
                    var reverse = EquipmentDepth(second, first, backward, liningClearance, cancellation,
                        requireIntersection: useBindPose);
                    if (Outside(coverage, reverse)) fit |= MergeOffsets(liningOffsets, forward);
                    else if (Outside(reverse, coverage)) fit |= MergeOffsets(liningOffsets, backward);
                }

                foreach (var neighbor in neighbors)
                {
                    if (neighbor == index) continue;
                    var (_, outer, _, _, outerSlot, outerCloth, _, _) = inputs[neighbor];
                    if (!surface.IsNear(outer)) continue;
                    var sameGarment = slot >= 0 && slot == outerSlot;
                    var underCape = slot == (int)BodyPart.Body && outerSlot == (int)BodyPart.Cape;
                    if (sameGarment && cloth && !outerCloth ||
                        slot == (int)BodyPart.Cape && outerSlot == (int)BodyPart.Body) continue;
                    var draped = underCape || sameGarment && outerCloth && !cloth;
                    foreach (var panel in panels)
                    {
                        if (!panel.IsNear(outer)) continue;
                        Array.Clear(forward, 0, forward.Length);
                        var coverage = EquipmentDepth(outer, panel, forward,
                            draped && outerCloth ? clothClearance : liningClearance, cancellation,
                            skin: draped, requireIntersection: useBindPose);
                        // A renderer may include lining and exterior belts or straps.
                        // Determine layer ownership for each connected piece.
                        if (draped
                                ? DrapedCover(coverage, underCape)
                                : QualifiedCover(coverage) && Outside(coverage, EquipmentDepth(panel, outer, cancellation: cancellation)))
                            fit |= MergeOffsets(liningOffsets, forward);
                    }
                }
                if (fit) offsets[index] = FitCoveredEquipment(pose, surface, liningOffsets, cancellation);
            }
            covers[index] = pose.FittedSurface(surface, offsets[index]);
        }

        for (var index = armorCount; index < inputs.Length; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var (pose, surface, matching, armorSource, _, _, canReplace, mobility) = inputs[index];
            if (!canReplace) continue;
            if (armorSource >= 0) surface = pose.FittedSurface(surface, offsets[armorSource]);
            var skinOffsets = new float[surface.Points.Length];
            var trial = new float[skinOffsets.Length];
            var fit = false;
            foreach (var item in matching)
            {
                var cover = covers[item];
                if (!cover.IsNear(surface)) continue;
                Array.Clear(trial, 0, trial.Length);
                var clearance = inputs[item].ClothShell ? clothClearance : skinClearance;
                var coverage = EquipmentDepth(cover, surface, trial, clearance, cancellation,
                    skin: true, requireIntersection: useBindPose, skinMobility: mobility);
                if (coverage.Covered != 0 && coverage.Near != 0) fit |= MergeOffsets(skinOffsets, trial);
            }
            if (fit) offsets[index] = FitCoveredEquipment(pose, surface, skinOffsets, cancellation, mobility);
        }
        return offsets;

        static bool Outside((int Covered, int Overlapping, int Near) outer,
            (int Covered, int Overlapping, int Near) inner) =>
            QualifiedCover(outer) &&
            (long)outer.Covered * inner.Overlapping > (long)inner.Covered * outer.Overlapping;

        static bool QualifiedCover((int Covered, int Overlapping, int Near) outside) =>
            outside.Near != 0 && outside.Covered >= 3 && 5 * outside.Covered >= 3 * outside.Overlapping;

        static bool DrapedCover((int Covered, int Overlapping, int Near) outside, bool cape) =>
            outside.Near != 0 && outside.Covered >= 3 && (cape ? 3 : 2) * outside.Covered >= outside.Overlapping;

        static bool MergeOffsets(float[] combined, float[] sample)
        {
            var changed = false;
            for (var vertex = 0; vertex < sample.Length; vertex++)
            {
                if (sample[vertex] <= combined[vertex]) continue;
                combined[vertex] = sample[vertex];
                changed = true;
            }
            return changed;
        }
    }

    private sealed partial class CharacterModelPresentation
    {
        private EquipmentContactWork _equipmentContactWork;

        private bool PrepareAppearanceContacts(GraphicsCharacter graphics, LOD[] levels)
        {
            if (levels == null) return true;
            if (_equipmentContactWork is { } work)
            {
                if (!work.Result.IsCompleted) return false;
                var offsets = work.Result.GetAwaiter().GetResult();
                while (work.Published < work.Targets.Length)
                {
                    var index = work.Published++;
                    var (skin, key) = work.Targets[index];
                    var fitted = RetainDerivedData(key, () => BuildEquipmentContact(skin.Authored, offsets[index]))[0] as Mesh;
                    if (fitted) skin.SetAuthored(fitted, key);
                    if (!HasAppearancePreparationTime) return false;
                }
                CancelEquipmentContact();
                return true;
            }

            var armor = graphics.ArmorSkinnedMeshRenderersPerBodySlot ?? [];
            var slots = _skins.Where(skin => skin.Renderer.enabled && !skin.Renderer.forceRenderingOff)
                .Select(skin => (Skin: skin, Slot: Array.FindIndex(armor, slot => slot?.Contains(skin.Renderer) == true)))
                .Where(row => row.Slot >= 0)
                .Select(row => (row.Skin, Slots: EquipmentSubMeshes(row.Skin.Authored, row.Skin.Renderer), row.Slot))
                .Where(row => row.Slots.Length != 0).ToArray();
            if (slots.Length == 0) return true;

            var covers = Enumerable.Range(0, slots.Length).ToArray();
            int[] Matching(CharacterModelSkin skin) => covers.Where(index =>
                SharesDetailLevel(levels, skin.Renderer, slots[index].Skin.Renderer)).ToArray();

            // Native cloth registers a deformer on the highest detail renderer only.
            // Its other renderers still represent the same exterior of the garment.
            var clothFamilies = slots.Where(row => row.Skin.Source.ClothOwner)
                .Select(row => (row.Slot, row.Skin.Renderer.transform.parent, EquipmentDetailFamily(row.Skin.Renderer)))
                .ToHashSet();

            var rows = slots.Select((row, index) =>
                (row.Skin, row.Slots, Covers: Matching(row.Skin), ArmorSource: index, row.Slot,
                    ClothShell: clothFamilies.Contains((row.Slot, row.Skin.Renderer.transform.parent,
                        EquipmentDetailFamily(row.Skin.Renderer))), HeadBones: (bool[])null)).ToList();
            foreach (var skin in _skins)
            {
                if (!skin.Renderer.enabled || skin.Renderer.forceRenderingOff || !IsJointSkin(skin.Renderer)) continue;
                var matching = Matching(skin);
                if (matching.Length == 0) continue;
                var materialSlots = SurfaceSubMeshes(skin.Authored, skin.Renderer, true);
                if (materialSlots.Length != 0)
                    rows.Add((skin, materialSlots, matching, Array.FindIndex(slots, row => row.Skin == skin), -1, false,
                        WardrobeHeadBones(skin.Renderer)));
            }

            var rig = graphics.transform.worldToLocalMatrix;
            var armorCount = slots.Length;
            // The editor changes a part while its preview animation keeps playing.
            // Fit its authored surfaces in the common bind pose so the same choice
            // can reuse the result as the current animation frame advances.
            var useBindPose = UsesStagedAppearanceFit(graphics);
            var prefix = useBindPose ? PreviewWardrobeContactKeyPrefix : "wardrobe-contact:";
            var outfitKey = $"{prefix}17:{EquipmentPose.Fingerprint(rows, rig, graphics.CharacterType, armorCount, useBindPose)}";
            var targets = rows.Select((row, index) => (row.Skin, Key: $"{outfitKey}:{index}")).ToArray();
            if (targets.All(target => _derivedData.ContainsKey(target.Key)))
            {
                foreach (var (skin, key) in targets)
                    if (RetainDerivedData(key, null)[0] is Mesh fitted && fitted) skin.SetAuthored(fitted, key);
                return true;
            }

            var poses = new Dictionary<CharacterModelSkin, EquipmentPose>();
            var copied = rows.Select(row =>
            {
                var source = row.Skin.Authored;
                if (!poses.TryGetValue(row.Skin, out var pose))
                    poses.Add(row.Skin, pose = new EquipmentPose(source, row.Skin.Renderer, rig, useBindPose));
                // The bind pose is a reference for the preview. Let the native
                // deformer keep its moving surfaces while the rigid layers are fitted.
                var canReplace = (!useBindPose || !row.Skin.Source.ClothOwner) &&
                                 (source.isReadable || CanCopyBlendShapeFrames(source));
                return (pose, pose.Surface(row.Slots), row.Covers, row.ArmorSource, row.Slot, row.ClothShell,
                    canReplace, WardrobeSkinMobility(source, row.HeadBones));
            }).ToArray();

            var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            // Only copied skinning inputs and the surface queries run off the render thread.
            var operation = Task.Run(async () =>
            {
                await SurfaceContactWorkers.WaitAsync(token).ConfigureAwait(false);
                try { return FitEquipmentContact(copied, armorCount, useBindPose, token); }
                finally { SurfaceContactWorkers.Release(); }
            }, token);
            _equipmentContactWork = new EquipmentContactWork(operation, cancellation, targets);
            return false;
        }

        private void CancelEquipmentContact()
        {
            var work = _equipmentContactWork;
            _equipmentContactWork = null;
            if (work == null) return;

            if (!work.Result.IsCompleted) work.Cancellation.Cancel();
            _ = work.Result.ContinueWith(task =>
            {
                _ = task.Exception;
                work.Cancellation.Dispose();
            }, TaskContinuationOptions.ExecuteSynchronously);
        }

        private static UnityEngine.Object[] BuildEquipmentContact(Mesh source, Vector3[] offsets)
        {
            if (offsets == null) return [new TextAsset("null")];
            var mesh = CopyReadableSkin(source);
            try
            {
                var points = mesh.vertices;
                for (var index = 0; index < points.Length; index++)
                    if (BodyShapeFinite(points[index])) points[index] -= offsets[index];
                mesh.vertices = points;
                return [mesh];
            }
            catch
            {
                UnityEngine.Object.Destroy(mesh);
                throw;
            }
        }
    }

    private sealed class EquipmentPose
    {
        internal readonly Vector3[] Rest;
        private readonly Vector3[] _posed;
        private readonly Matrix4x4[] _toPose;
        private readonly Matrix4x4 _toActor;
        private readonly Matrix4x4 _fromActor;
        private readonly GroomWardrobe.ContourGeometry _geometry;
        private int[] _welds;
        internal int[] Welds => _welds ??= EquipmentWelds(Rest);

        internal EquipmentPose(Mesh source, SkinnedMeshRenderer renderer, Matrix4x4 rig, bool useBindPose)
        {
            _geometry = GroomWardrobe.ReadContourGeometry(source);
            Rest = _geometry.Vertices;
            _posed = new Vector3[Rest.Length];
            _toActor = rig * renderer.localToWorldMatrix;
            _fromActor = _toActor.inverse;

            var morph = NativeBodyShapeFrame(source);
            var native = NativeBodyShapeFrame(renderer.sharedMesh);
            var muscle = morph < 0 || native < 0 ? 0f : renderer.GetBlendShapeWeight(native);
            Vector3[] deformation = null;
            if (muscle != 0f && source.GetBlendShapeFrameCount(morph) == 1)
            {
                var frame = source.GetBlendShapeFrameWeight(morph, 0);
                if (frame > 0f)
                {
                    deformation = new Vector3[Rest.Length];
                    source.GetBlendShapeFrameVertices(morph, 0, deformation, null, null);
                    muscle /= frame;
                }
            }
            if (useBindPose)
            {
                for (var index = 0; index < Rest.Length; index++)
                    _posed[index] = _toActor.MultiplyPoint3x4(ShapedPoint(index));
                return;
            }

            _toPose = new Matrix4x4[Rest.Length];
            var weights = source.boneWeights;
            var poses = source.bindposes;
            var bones = renderer.bones;
            var frames = new Matrix4x4[poses.Length];
            for (var index = 0; index < frames.Length; index++)
                frames[index] = index < bones.Length && bones[index]
                    ? rig * bones[index].localToWorldMatrix * poses[index]
                    : _toActor;
            for (var index = 0; index < Rest.Length; index++)
            {
                var transform = index < weights.Length ? Blend(weights[index]) : _toActor;
                var posed = transform.MultiplyPoint3x4(ShapedPoint(index));
                _posed[index] = BodyShapeFinite(posed) ? posed : _toActor.MultiplyPoint3x4(Rest[index]);
                _toPose[index] = transform;
            }

            Vector3 ShapedPoint(int index) => deformation == null ? Rest[index] : Rest[index] + deformation[index] * muscle;

            Matrix4x4 Blend(BoneWeight weight)
            {
                if (weight.weight0 == 1f && weight.boneIndex0 >= 0 && weight.boneIndex0 < frames.Length)
                    return frames[weight.boneIndex0];
                var frame = new Matrix4x4();
                var sum = 0f;
                for (var index = 0; index < 4; index++)
                {
                    var influence = BodyShapeWeight(weight, index);
                    var bone = BodyShapeWeightIndex(weight, index);
                    if (influence <= 0f || bone < 0 || bone >= frames.Length) continue;
                    var part = frames[bone];
                    for (var column = 0; column < 4; column++)
                        frame.SetColumn(column, frame.GetColumn(column) + part.GetColumn(column) * influence);
                    sum += influence;
                }
                return sum > 0f && Mathf.Abs(frame.determinant) > 1e-8f ? frame : _toActor;
            }
        }

        internal EquipmentSurface Surface(int[] materialSlots) =>
            new(_posed, materialSlots.SelectMany(slot => _geometry.Triangles[slot]).ToArray());

        internal EquipmentSurface FittedSurface(EquipmentSurface original, Vector3[] offsets)
        {
            if (offsets == null) return original;
            var points = new Vector3[_posed.Length];
            for (var index = 0; index < points.Length; index++)
                points[index] = _posed[index] - (_toPose?[index] ?? _toActor).MultiplyVector(offsets[index]);
            return new EquipmentSurface(points, original.Triangles);
        }

        internal Vector3 ToRestDirection(int index, Vector3 direction) =>
            (_toPose?[index].inverse ?? _fromActor).MultiplyVector(direction);

        internal static string Fingerprint(
            IEnumerable<(CharacterModelSkin Skin, int[] Slots, int[] Covers, int ArmorSource, int Slot, bool ClothShell,
                bool[] HeadBones)> rows,
            Matrix4x4 rig, GraphicsCharacterDefinitions.CharacterType mode, int armorCount, bool useBindPose)
        {
            using var sha = CustomModels.CreateAssetSha256();
            using var stream = new CustomModels.FingerprintHashStream(sha);
            using var writer = new CustomModels.FingerprintWriter(stream);
            var bonesSeen = new Dictionary<Transform, int>();
            writer.Write((int)mode);
            writer.Write(armorCount);
            writer.Write(useBindPose);
            foreach (var (skin, slots, covers, armorSource, armorSlot, clothShell, headBones) in rows)
            {
                writer.Write(skin.AuthoredIdentity);
                writer.Write(slots.Length);
                foreach (var slot in slots) writer.Write(slot);
                writer.Write(covers.Length);
                foreach (var cover in covers) writer.Write(cover);
                writer.Write(armorSource);
                writer.Write(armorSlot);
                writer.Write(clothShell);
                writer.Write(headBones?.Length ?? 0);
                if (headBones != null)
                    foreach (var head in headBones) writer.Write(head);
                var renderer = skin.Renderer;
                var morph = NativeBodyShapeFrame(renderer.sharedMesh);
                writer.Write(morph < 0 ? 0 : Mathf.RoundToInt(renderer.GetBlendShapeWeight(morph) * 100f));
                WritePose(rig * renderer.localToWorldMatrix);
                if (useBindPose) continue;
                var bones = renderer.bones;
                writer.Write(bones.Length);
                foreach (var bone in bones)
                {
                    if (!bone) { writer.Write(-1); continue; }
                    if (bonesSeen.TryGetValue(bone, out var slot)) { writer.Write(slot); continue; }
                    writer.Write(bonesSeen.Count);
                    bonesSeen.Add(bone, bonesSeen.Count);
                    WritePose(rig * bone.localToWorldMatrix);
                }
            }
            writer.Flush();
            sha.TransformFinalBlock([], 0, 0);
            return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();

            void WritePose(Matrix4x4 frame)
            {
                for (var index = 0; index < 12; index++)
                    writer.Write(Mathf.RoundToInt(frame[index / 3 * 4 + index % 3] * 1000f));
            }
        }
    }
    private const float CollarMotionClearance = .010f;

    private sealed class WardrobeSurface(int[] triangles, Vector3[] neutral, Vector3[] upper, Vector3[] lower)
    {
        internal readonly int[] Triangles = triangles;
        internal readonly Vector3[] Neutral = neutral, Upper = upper, Lower = lower;
    }

    private sealed class WardrobeContactInput(WardrobeSurface skin, Vector3[] vertices, Vector3[] normals,
        bool headAttachment, float[] skinMobility, List<(WardrobeSurface Surface, Matrix4x4 ToSkin)> garments)
    {
        internal readonly WardrobeSurface Skin = skin;
        internal readonly Vector3[] Vertices = vertices, Normals = normals;
        internal readonly bool HeadAttachment = headAttachment;
        internal readonly float[] SkinMobility = skinMobility;
        internal readonly List<(WardrobeSurface Surface, Matrix4x4 ToSkin)> Garments = garments;
    }

    private static WardrobeContactInput CaptureWardrobeContact(
        BodyShapeRenderer skin, Mesh mesh, IReadOnlyList<(BodyShapeRenderer Row, Mesh Mesh, Matrix4x4 ToSkin)> wardrobe,
        float neutral, bool[] headBones, Dictionary<BodyShapeRenderer, WardrobeSurface> garmentSurfaces)
    {
        var triangles = SurfaceTriangles(mesh, skin.Renderer, true);
        var rest = ReadBodyShapeRest(mesh);
        var skinSurface = CaptureSurface(mesh, rest, skin, triangles);
        var garments = new List<(WardrobeSurface Surface, Matrix4x4 ToSkin)>(wardrobe.Count);
        foreach (var (row, garment, toSkin) in wardrobe)
        {
            if (!garmentSurfaces.TryGetValue(row, out var surface))
            {
                var garmentTriangles = SurfaceTriangles(garment, row.Renderer, false);
                surface = garmentTriangles.Length == 0 ? null :
                    CaptureSurface(garment, ReadBodyShapeRest(garment), row, garmentTriangles);
                garmentSurfaces.Add(row, surface);
            }
            if (surface != null) garments.Add((surface, toSkin));
        }
        return new WardrobeContactInput(skinSurface, rest.Vertices, rest.Normals, skin.HeadAttachment,
            WardrobeSkinMobility(mesh, headBones), garments);

        WardrobeSurface CaptureSurface(Mesh source, BodyShapeRest shape, BodyShapeRenderer row, int[] surfaceTriangles)
        {
            var nativeWeight = row.HeadAttachment ? neutral : (float?)null;
            return new WardrobeSurface(surfaceTriangles,
                BodySurfaceAt(source, shape, row.UseNativeFrame, neutral, neutral),
                neutral < 100f ? BodySurfaceAt(source, shape, row.UseNativeFrame, 100f, neutral, nativeWeight) : null,
                neutral > 0f ? BodySurfaceAt(source, shape, row.UseNativeFrame, 0f, neutral, nativeWeight) : null);
        }
    }

    private static (Vector3[] Positive, Vector3[] Negative) WardrobeClearanceFrames(
        WardrobeContactInput input, CancellationToken cancellation)
    {
        var triangles = input.Skin.Triangles;
        if (triangles.Length == 0) return default;
        var neutralSkin = input.Skin.Neutral;
        var region = new Bounds(neutralSkin[triangles[0]], Vector3.zero);
        foreach (var index in triangles) region.Encapsulate(neutralSkin[index]);
        region.Expand(WardrobeReach * 2f);
        var neutralNormals = input.Normals;
        var vertexCount = input.Vertices.Length;
        using var workspace = SurfaceContactWorkspace.Rent(0, 0);
        workspace.PrepareWardrobeFit(vertexCount);
        var upperCorrection = workspace.UpperCorrection;
        var lowerCorrection = workspace.LowerCorrection;
        var sampled = workspace.SampledSkin;
        int[] groups = null;
        Dictionary<(int First, int Last), int> edges = null;
        float[] mobility = null;
        foreach (var (garment, toSkin) in input.Garments)
        {
            cancellation.ThrowIfCancellationRequested();
            // Each garment can share its captured local positions across several skin parts.
            // The worker applies the bind transform for the specific part it is fitting.
            var neutralGarment = workspace.NeutralGarment;
            ProjectGarment(garment.Neutral, neutralGarment);
            if (neutralGarment.IsEmpty) continue;
            Check(input.Skin.Upper, garment.Upper, upperCorrection);
            Check(input.Skin.Lower, garment.Lower, lowerCorrection);

            void ProjectGarment(Vector3[] points, ContactSurface surface)
            {
                var projected = workspace.ProjectedGarment(points.Length);
                for (var index = 0; index < points.Length; index++)
                {
                    if ((index & 255) == 0) cancellation.ThrowIfCancellationRequested();
                    projected[index] = toSkin.MultiplyPoint3x4(points[index]);
                }
                surface.Rebuild(projected, garment.Triangles, WardrobeReach, region, cancellation);
            }

            void Check(Vector3[] posed, Vector3[] posedGarment, float[] correction)
            {
                if (posed == null) return;
                var garmentMoves = !ReferenceEquals(posedGarment, garment.Neutral);
                if (!garmentMoves && ReferenceEquals(posed, neutralSkin)) return;
                var endpointGarment = garmentMoves ? workspace.EndpointGarment : neutralGarment;
                if (garmentMoves) ProjectGarment(posedGarment, endpointGarment);
                if (endpointGarment.IsEmpty) return;
                Array.Clear(sampled, 0, vertexCount);
                for (var index = 0; index < triangles.Length; index += 3)
                {
                    if ((index & 255) == 0) cancellation.ThrowIfCancellationRequested();
                    var a = triangles[index];
                    var b = triangles[index + 1];
                    var c = triangles[index + 2];
                    if (!HasWardrobeSkinContact(input.SkinMobility, a, b, c)) continue;
                    if (!neutralGarment.Near(neutralSkin[a]) && !neutralGarment.Near(neutralSkin[b]) &&
                        !neutralGarment.Near(neutralSkin[c])) continue;
                    CheckVertex(a);
                    CheckVertex(b);
                    CheckVertex(c);
                    // Large collar triangles can cross beneath the armour without a visible vertex.
                    var middle = Clearance((neutralSkin[a] + neutralSkin[b] + neutralSkin[c]) / 3f,
                        (posed[a] + posed[b] + posed[c]) / 3f,
                        (neutralNormals[a] + neutralNormals[b] + neutralNormals[c]).normalized);
                    correction[a] = Mathf.Max(correction[a], middle);
                    correction[b] = Mathf.Max(correction[b], middle);
                    correction[c] = Mathf.Max(correction[c], middle);
                    CheckPatch(a, b, c);
                    CheckPatch(b, c, a);
                    CheckPatch(c, a, b);
                }

                void CheckPatch(int near, int first, int last)
                {
                    var previous = (neutralSkin[near] * 4f + neutralSkin[first] + neutralSkin[last]) / 6f;
                    var current = (posed[near] * 4f + posed[first] + posed[last]) / 6f;
                    var direction = (neutralNormals[near] * 4f + neutralNormals[first] + neutralNormals[last]).normalized;
                    var offset = Clearance(previous, current, direction);
                    correction[near] = Mathf.Max(correction[near], offset);
                    correction[first] = Mathf.Max(correction[first], offset);
                    correction[last] = Mathf.Max(correction[last], offset);
                }

                void CheckVertex(int vertex)
                {
                    if (sampled[vertex]) return;
                    sampled[vertex] = true;
                    correction[vertex] = Mathf.Max(correction[vertex],
                        Clearance(neutralSkin[vertex], posed[vertex], neutralNormals[vertex].normalized));
                }

                float Clearance(Vector3 from, Vector3 to, Vector3 direction)
                {
                    var clearance = WardrobeClearance + (input.HeadAttachment ? CollarMotionClearance : 0f);
                    if (!endpointGarment.Project(to, direction, out var current, out _) ||
                        current < -clearance + .0003f ||
                        !neutralGarment.Project(from, direction, out var previous, out _) || previous > -.0003f ||
                        current - previous < .0003f)
                        return 0f;
                    // Head rotation consumes some of the neutral collar clearance.
                    // Limit the correction to the growth contributed by the slider.
                    return Mathf.Min(Mathf.Min(current + clearance, current - previous), .016f);
                }
            }
        }
        return (TurnInward(upperCorrection), TurnInward(lowerCorrection));

        Vector3[] TurnInward(float[] correction)
        {
            if (Array.FindIndex(correction, 0, vertexCount, static value => value > 0f) < 0) return null;
            // Both slider endpoints use the same skin welds and edge topology.
            if (groups == null)
            {
                groups = workspace.WardrobeWelds;
                var welded = workspace.ExactRepresentatives;
                welded.Clear();
                for (var index = 0; index < vertexCount; index++)
                {
                    var point = input.Vertices[index];
                    if (!welded.TryGetValue(point, out var primary)) welded.Add(point, primary = index);
                    groups[index] = primary;
                }
                edges = BodyShapeEdges(triangles, groups, workspace.Edges);
                mobility = WeldWardrobeSkinMobility(input.SkinMobility, groups, vertexCount);
            }
            for (var index = 0; index < vertexCount; index++)
            {
                var primary = groups[index];
                correction[primary] = Mathf.Max(correction[primary], correction[index]);
            }
            var eased = workspace.EasedCorrection;
            Array.Copy(correction, eased, vertexCount);
            foreach (var (first, last) in edges.Keys)
            {
                var fade = Vector3.Distance(input.Vertices[first], input.Vertices[last]) * .8f;
                eased[first] = Mathf.Max(eased[first], correction[last] - fade);
                eased[last] = Mathf.Max(eased[last], correction[first] - fade);
            }
            Vector3[] offsets = null;
            for (var index = 0; index < vertexCount; index++)
            {
                var primary = groups[index];
                var distance = eased[primary] * (mobility?[primary] ?? 1f);
                if (distance <= 0f) continue;
                var offset = -neutralNormals[primary].normalized * distance;
                if (offset == Vector3.zero) continue;
                offsets ??= new Vector3[vertexCount];
                offsets[index] = offset;
            }
            return offsets;
        }
    }

    private static bool TryWardrobeFrame(Transform[] garmentBones, BodyShapeRest garmentRest,
        Transform[] skinBones, BodyShapeRest skinRest, bool headAttachment, out Matrix4x4 toSkin)
    {
        if (headAttachment)
        {
            // A high collar can use a distinct head bind pose. The neck defines its shared torso frame.
            var neck = Array.FindIndex(skinBones, bone => bone && bone.name == "Bip001 Neck");
            var collar = neck < 0 ? -1 : Array.IndexOf(garmentBones, skinBones[neck]);
            if (collar >= 0 && collar < garmentRest.BindPoses.Length && neck < skinRest.BindPoses.Length)
            {
                toSkin = skinRest.BindPoses[neck].inverse * garmentRest.BindPoses[collar];
                return BodyShapeFinite(toSkin.determinant) && Mathf.Abs(toSkin.determinant) > 1e-8f;
            }
        }
        return TrySkinPaletteFrame(garmentBones, garmentRest.BindPoses, skinBones, skinRest.BindPoses,
            out toSkin, out _, out _, resolvePalette: false);
    }

    private static Vector3[] BodySurfaceAt(Mesh mesh, BodyShapeRest rest, bool usesMuscle, float value, float neutral,
        float? nativeWeight = null)
    {
        var difference = value - neutral;
        var channel = difference == 0f ? -1 : mesh.GetBlendShapeIndex(difference > 0f ? BodyVolumePositive : BodyVolumeNegative);
        var appliesMuscle = usesMuscle && rest.Muscular != null;
        if (!appliesMuscle && channel < 0) return rest.Vertices;

        var points = (Vector3[])rest.Vertices.Clone();
        if (appliesMuscle)
        {
            var amount = (nativeWeight ?? value) * .01f;
            for (var index = 0; index < points.Length; index++) points[index] += rest.Muscular[index] * amount;
        }
        if (channel < 0) return points;
        var delta = new Vector3[points.Length];
        mesh.GetBlendShapeFrameVertices(channel, 0, delta, null, null);
        var weight = Mathf.Abs(difference) / mesh.GetBlendShapeFrameWeight(channel, 0);
        for (var index = 0; index < points.Length; index++) points[index] += delta[index] * weight;
        return points;
    }

    private static bool CanCopyBlendShapeFrames(Mesh source)
    {
        // Imported meshes can have distinct channels with the same name. Unity's frame API cannot recreate them.
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var shape = 0; shape < source.blendShapeCount; shape++)
        {
            if (!names.Add(source.GetBlendShapeName(shape))) return false;
            var previous = float.NegativeInfinity;
            for (var frame = 0; frame < source.GetBlendShapeFrameCount(shape); frame++)
            {
                var weight = source.GetBlendShapeFrameWeight(shape, frame);
                if (!(weight > previous) || float.IsInfinity(weight)) return false;
                previous = weight;
            }
        }
        return true;
    }

    private static Mesh CopyReadableSkin(Mesh source,
        Action<int, float, Vector3[], Vector3[], Vector3[]> change = null)
    {
        var mesh = ReadNativeRestMesh(source, readable => UnityEngine.Object.Instantiate(readable));
        try
        {
            mesh.name = source.name;
            if (!source.isReadable)
            {
                mesh.bounds = source.bounds;
                mesh.bindposes = source.bindposes;
                mesh.boneWeights = source.boneWeights;
            }
            if (!source.isReadable || change != null) CopyFrames(source, mesh, change);
            return mesh;
        }
        catch
        {
            UnityEngine.Object.Destroy(mesh);
            throw;
        }
    }

    private static void CopyFrames(Mesh source, Mesh target,
        Action<int, float, Vector3[], Vector3[], Vector3[]> change)
    {
        target.ClearBlendShapes();
        var p = new Vector3[source.vertexCount];
        var n = new Vector3[source.vertexCount];
        var t = new Vector3[source.vertexCount];
        for (var shape = 0; shape < source.blendShapeCount; shape++)
        for (var frame = 0; frame < source.GetBlendShapeFrameCount(shape); frame++)
        {
            var weight = source.GetBlendShapeFrameWeight(shape, frame);
            source.GetBlendShapeFrameVertices(shape, frame, p, n, t);
            change?.Invoke(shape, weight, p, n, t);
            target.AddBlendShapeFrame(source.GetBlendShapeName(shape), weight, p, n, t);
        }
    }

    private static Mesh BuildWardrobeClearanceMesh(Mesh source, (Vector3[] Positive, Vector3[] Negative) frames, float neutral)
    {
        var positive = source.GetBlendShapeIndex(BodyVolumePositive);
        var negative = source.GetBlendShapeIndex(BodyVolumeNegative);
        var mesh = CopyReadableSkin(source, positive >= 0 || negative >= 0 ? ApplyClearance : null);
        try
        {
            if (positive < 0) AddChannel(BodyVolumePositive, frames.Positive, 100f - neutral);
            if (negative < 0) AddChannel(BodyVolumeNegative, frames.Negative, neutral);
            return mesh;
        }
        catch
        {
            UnityEngine.Object.Destroy(mesh);
            throw;
        }

        void ApplyClearance(int shape, float weight, Vector3[] positions, Vector3[] _, Vector3[] __)
        {
            if (shape == positive) Add(positions, frames.Positive, weight, 100f - neutral);
            if (shape == negative) Add(positions, frames.Negative, weight, neutral);
        }

        void AddChannel(string name, Vector3[] correction, float range)
        {
            var positions = new Vector3[mesh.vertexCount];
            Add(positions, correction, 100f, range);
            mesh.AddBlendShapeFrame(name, 100f, positions, null, null);
        }

        static void Add(Vector3[] positions, Vector3[] correction, float frame, float range)
        {
            if (correction == null) return;
            for (var i = 0; i < positions.Length; i++) positions[i] += correction[i] * (frame / range);
        }
    }

    internal static (int First, int Second, float Factor) BlendShapeFrameSample(Mesh mesh, int channel, float weight)
    {
        var count = mesh.GetBlendShapeFrameCount(channel);
        if (count == 0) return (-1, -1, float.NaN);
        var firstWeight = mesh.GetBlendShapeFrameWeight(channel, 0);
        var lastWeight = mesh.GetBlendShapeFrameWeight(channel, count - 1);
        if (lastWeight < 0f && weight >= lastWeight)
            return (count - 1, -1, 1f - weight / lastWeight);
        if (count == 1 || firstWeight > 0f && weight <= firstWeight)
            return (-1, 0, weight / firstWeight);
        var second = 1;
        while (second < count - 1 && weight > mesh.GetBlendShapeFrameWeight(channel, second)) second++;
        var lower = mesh.GetBlendShapeFrameWeight(channel, second - 1);
        var upper = mesh.GetBlendShapeFrameWeight(channel, second);
        return (second - 1, second, (weight - lower) / (upper - lower));
    }

    private static int[] WeldContactVertices(Vector3[] points, out Dictionary<Vector3Int, int> representatives,
        Dictionary<Vector3Int, int> workspace = null)
    {
        var keys = workspace ?? new Dictionary<Vector3Int, int>(points.Length);
        keys.Clear();
        var groups = new int[points.Length];
        for (var index = 0; index < points.Length; index++)
        {
            var cell = Vector3Int.RoundToInt(points[index] / .00001f);
            if (!keys.TryGetValue(cell, out var representative)) keys.Add(cell, representative = index);
            groups[index] = representative;
        }
        representatives = keys;
        return groups;
    }

    private static Mesh RepairNoseSurface(Mesh source, int[] triangles, Matrix4x4 anatomy, float noseHeight, float noseWidth)
    {
        if (triangles.Length == 0 || !source.isReadable && !CanCopyBlendShapeFrames(source)) return null;
        var rest = ReadBodyShapeRest(source);
        var points = rest.Vertices;
        if (rest.Normals.Length != points.Length) return null;
        var groups = WeldContactVertices(points, out var representatives);
        var local = points.Select(anatomy.MultiplyPoint3x4).ToArray();
        var nearNostril = new bool[points.Length];
        foreach (var index in representatives.Values)
        {
            var position = local[index];
            var side = Mathf.Abs(position.x);
            nearNostril[index] = side >= .18f && Mathf.Abs(side - noseWidth) <= .4f &&
                                 Mathf.Abs(position.y - noseHeight) <= .4f && position.z >= .12f;
        }

        // A displaced center can be far from the nostril. Find it through its
        // neighbors, then collect its full ring to test that the ring is intact.
        var candidates = new bool[points.Length];
        for (var index = 0; index < triangles.Length; index += 3)
        {
            var first = groups[triangles[index]];
            var second = groups[triangles[index + 1]];
            var third = groups[triangles[index + 2]];
            if (nearNostril[first] || nearNostril[second] || nearNostril[third])
                candidates[first] = candidates[second] = candidates[third] = true;
        }
        var neighbours = new Dictionary<int, HashSet<int>>();
        for (var index = 0; index < triangles.Length; index += 3)
        {
            var first = groups[triangles[index]];
            var second = groups[triangles[index + 1]];
            var third = groups[triangles[index + 2]];
            AddEdge(first, second);
            AddEdge(second, third);
            AddEdge(third, first);
        }

        var repairs = new Dictionary<int, (Vector3 Point, Vector3 Normal)>();
        foreach (var entry in neighbours)
        {
            var index = entry.Key;
            var ring = entry.Value;
            if (ring.Count < 5) continue;
            var side = Mathf.Sign(local[ring.First()].x);
            var center = Vector3.zero;
            var normal = Vector3.zero;
            var nearest = float.PositiveInfinity;
            var valid = true;
            foreach (var neighbour in ring)
            {
                if (!nearNostril[neighbour] || side * local[neighbour].x < .18f)
                {
                    valid = false;
                    break;
                }
                center += points[neighbour];
                normal += rest.Normals[neighbour];
                nearest = Mathf.Min(nearest, (points[neighbour] - points[index]).sqrMagnitude);
            }
            if (!valid || nearest < .016f * .016f) continue;
            center /= ring.Count;
            var radius = ring.Max(neighbour => (points[neighbour] - center).magnitude);
            // A displaced vertex can pull an otherwise intact nostril ring across the face.
            if (radius > .010f || nearest < 6.25f * radius * radius || normal.sqrMagnitude < .1f) continue;
            normal.Normalize();
            repairs.Add(index, (center - normal * Mathf.Min(.00065f, radius * .12f), normal));
        }
        if (repairs.Count == 0) return null;
        var mesh = CopyReadableSkin(source);
        try
        {
            var vertices = (Vector3[])points.Clone();
            var normals = (Vector3[])rest.Normals.Clone();
            var tangents = (Vector4[])rest.Tangents.Clone();
            for (var index = 0; index < vertices.Length; index++)
            {
                if (!repairs.TryGetValue(groups[index], out var repair)) continue;
                vertices[index] = repair.Point;
                normals[index] = Vector3.Lerp(normals[index], repair.Normal, .65f).normalized;
                if (tangents.Length != vertices.Length) continue;
                var tangent = Vector3.ProjectOnPlane(tangents[index], normals[index]).normalized;
                if (tangent != Vector3.zero) tangents[index] = new Vector4(tangent.x, tangent.y, tangent.z, tangents[index].w);
            }
            mesh.vertices = vertices;
            mesh.normals = normals;
            if (tangents.Length == vertices.Length) mesh.tangents = tangents;
            mesh.bounds = source.bounds;
            return mesh;
        }
        catch
        {
            UnityEngine.Object.Destroy(mesh);
            throw;
        }

        void AddEdge(int first, int last)
        {
            if (first == last) return;
            if (candidates[first]) Add(first, last);
            if (candidates[last]) Add(last, first);
        }

        void Add(int from, int to)
        {
            if (!neighbours.TryGetValue(from, out var ring)) neighbours.Add(from, ring = []);
            ring.Add(to);
        }
    }

    private sealed class GroomAlphaMask
    {
        private readonly int _width;
        private readonly int _height;
        private readonly byte[] _alpha;
        internal readonly string Fingerprint;

        internal GroomAlphaMask(Texture2D texture)
        {
            const int maximumSize = 256;
            var scale = Mathf.Min(1f, (float)maximumSize / Mathf.Max(texture.width, texture.height));
            _width = Mathf.Max(1, Mathf.RoundToInt(texture.width * scale));
            _height = Mathf.Max(1, Mathf.RoundToInt(texture.height * scale));
            var pixels = ReadCharacterModelLinearPixels(texture, _width, _height);
            Fingerprint = CustomUI.CustomModels.TextureRgba32LinearFingerprint(_width, _height, pixels, pixels.Length);
            _alpha = new byte[_width * _height];
            for (var index = 0; index < _alpha.Length; index++) _alpha[index] = pixels[index * 4 + 3];
        }

        internal float Sample(Vector2 uv)
        {
            var x = Mathf.Clamp(Mathf.FloorToInt(uv.x * _width), 0, _width - 1);
            var y = Mathf.Clamp(Mathf.FloorToInt(uv.y * _height), 0, _height - 1);
            return _alpha[y * _width + x] / 255f;
        }

        internal float Coverage(Vector2 uv)
        {
            var across = new Vector2(0.65f / _width, 0f);
            var up = new Vector2(0f, 0.65f / _height);
            return (Sample(uv) + Sample(uv + across + up) + Sample(uv + across - up) +
                    Sample(uv - across + up) + Sample(uv - across - up)) * .2f;
        }
    }

    private readonly struct GroomCutout(GroomAlphaMask mask, float cutoff)
    {
        internal readonly GroomAlphaMask Mask = mask;
        internal readonly float Cutoff = cutoff;
        internal string Key => Mask == null ? string.Empty : FormattableString.Invariant($"{Mask.Fingerprint}/{Cutoff:R}");
    }

    private static readonly ConditionalWeakTable<Texture2D, GroomAlphaMask> GroomAlphaMasks = new();
    private static readonly int GroomMainTexture = Shader.PropertyToID("_MainTex");
    private static readonly int GroomAlphaCutoff = Shader.PropertyToID("_Cutoff");

    private static GroomCutout ReadGroomCutout(SkinnedMeshRenderer renderer)
    {
        var materials = renderer.sharedMaterials;
        if (renderer.sharedMesh.subMeshCount != 1 || materials.Length != 1 ||
            SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return default;
        var material = materials[0];
        if (!material ||
            !material.HasProperty(GroomMainTexture) || !material.HasProperty(GroomAlphaCutoff) ||
            material.GetTextureScale("_MainTex") != Vector2.one || material.GetTextureOffset("_MainTex") != Vector2.zero)
            return default;
        var cutoff = material.GetFloat(GroomAlphaCutoff);
        return cutoff is > 0f and < 1f &&
               CharacterModelMaterial.NativeTexture(material, GroomMainTexture) is Texture2D texture && texture
            ? new GroomCutout(GroomAlphaMasks.GetValue(texture, static source => new GroomAlphaMask(source)), cutoff)
            : default;
    }

    private static Vector2[] SeatUpperLipTexture(Vector2[] uv, int[] triangles, Vector3[] points, int[] groups,
        float[] distance, Matrix4x4 anatomy, Vector4 landmarks, GroomCutout cutout)
    {
        const int subdivisions = 12;
        const float maximumUvShift = .07f;
        if (uv.Length != points.Length) return null;
        var targets = (Vector2[])uv.Clone();
        var influence = new float[uv.Length];
        var attached = new bool[uv.Length];
        for (var index = 0; index < triangles.Length; index += 3)
        {
            var a = triangles[index];
            var b = triangles[index + 1];
            var c = triangles[index + 2];
            if (Mathf.Min(distance[groups[a]], Mathf.Min(distance[groups[b]], distance[groups[c]])) > .019f) continue;
            // A card can overhang the lip even where the face has no perpendicular projection.
            attached[a] = attached[b] = attached[c] = true;
        }
        var nearest = Enumerable.Repeat(maximumUvShift * maximumUvShift, uv.Length).ToArray();
        var targetCoverage = Mathf.Min(.95f, cutout.Cutoff + .28f);
        for (var index = 0; index < uv.Length; index++)
        {
            if (!attached[index] || cutout.Mask.Sample(uv[index]) >= cutout.Cutoff) continue;
            var local = anatomy.MultiplyPoint3x4(points[index]);
            var fromLip = Mathf.InverseLerp(landmarks.y - .22f, landmarks.y + .04f, local.y);
            var fromNose = Mathf.InverseLerp(landmarks.x + .16f, landmarks.x - .12f, local.y);
            var fromCorner = Mathf.InverseLerp(landmarks.w * 1.1f, landmarks.w * .65f, Mathf.Abs(local.x));
            var onFace = Mathf.InverseLerp(.03f, .24f, local.z);
            influence[index] = Mathf.SmoothStep(0f, 1f, fromLip) * Mathf.SmoothStep(0f, 1f, fromNose) *
                               Mathf.SmoothStep(0f, 1f, fromCorner) * Mathf.SmoothStep(0f, 1f, onFace);
        }
        if (!influence.Any(weight => weight > .01f)) return null;

        // Search the incident UV triangles so the root borrows opaque strands from its own card island.
        for (var index = 0; index < triangles.Length; index += 3)
        {
            var a = triangles[index];
            var b = triangles[index + 1];
            var c = triangles[index + 2];
            if (Mathf.Max(influence[a], Mathf.Max(influence[b], influence[c])) <= .01f) continue;
            for (var u = 0; u <= subdivisions; u++)
            for (var v = 0; v <= subdivisions - u; v++)
            {
                var sample = uv[a] + ((uv[b] - uv[a]) * u + (uv[c] - uv[a]) * v) / subdivisions;
                if (cutout.Mask.Coverage(sample) < targetCoverage) continue;
                Offer(a, sample);
                Offer(b, sample);
                Offer(c, sample);
            }
        }
        var offsets = new Vector3[uv.Length];
        for (var index = 0; index < uv.Length; index++)
            offsets[index] = (targets[index] - uv[index]) * influence[index];
        LimitSurfaceOffsets(uv.Select(value => (Vector3)value).ToArray(), triangles,
            Enumerable.Range(0, uv.Length).ToArray(), offsets, Matrix4x4.identity, preserveShape: false);
        if (!offsets.Any(offset => offset.sqrMagnitude > 1e-10f)) return null;
        for (var index = 0; index < uv.Length; index++) uv[index] += (Vector2)offsets[index];
        return uv;

        void Offer(int vertex, Vector2 sample)
        {
            if (influence[vertex] <= .01f) return;
            var change = (sample - uv[vertex]).sqrMagnitude;
            if (change >= nearest[vertex]) return;
            nearest[vertex] = change;
            targets[vertex] = sample;
        }
    }

    private static void SetGroomRootUv(Mesh target, Vector2[] rootUv, int dimension)
    {
        // Source groom shaders can pack strand direction into the remaining UV0 components.
        switch (dimension)
        {
            case 2:
                target.uv = rootUv;
                break;
            case 3:
            {
                var packed = new List<Vector3>(rootUv.Length);
                target.GetUVs(0, packed);
                for (var index = 0; index < rootUv.Length; index++)
                    packed[index] = new Vector3(rootUv[index].x, rootUv[index].y, packed[index].z);
                target.SetUVs(0, packed);
                break;
            }
            case 4:
            {
                var packed = new List<Vector4>(rootUv.Length);
                target.GetUVs(0, packed);
                for (var index = 0; index < rootUv.Length; index++)
                    packed[index] = new Vector4(rootUv[index].x, rootUv[index].y, packed[index].z, packed[index].w);
                target.SetUVs(0, packed);
                break;
            }
        }
    }

    private const float GroomContactReach = .024f;

    private const string GroomWardrobeProfileKeyPrefix = "groom-wardrobe:";

    private sealed class GroomWardrobe : IDisposable
    {
        private const int Columns = 96, Rows = 64;
        private const float Bottom = -.16f, Top = .24f;
        private const float BackHalfWidth = .26f;
        private const float BackColumnWidth = 2f * BackHalfWidth / Columns;
        private const float RowHeight = (Top - Bottom) / (Rows - 1);
        private const float HairFitStart = -2.65f;
        private const float Turn = 2f * Mathf.PI;
        private static readonly Vector2[] RadialDirections = Enumerable.Range(0, Columns).Select(column =>
        {
            var angle = column * Turn / Columns;
            return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        }).ToArray();
        private static readonly Vector4 TempleBounds = new(-.43f, .30f, -2.23f, -1.43f);
        private static readonly int Enabled = Shader.PropertyToID("_UBGroomWardrobe");
        private static readonly int BeardMode = Shader.PropertyToID("_UBGroomWardrobeBeard");
        private static readonly int Profile = Shader.PropertyToID("_UBGroomWardrobeProfile");
        private static readonly int ProfileGrid = Shader.PropertyToID("_UBGroomWardrobeProfile_TexelSize");
        private static readonly int FromWorld = Shader.PropertyToID("_UBGroomWardrobeFromWorld");
        private static readonly int ToWorld = Shader.PropertyToID("_UBGroomWardrobeToWorld");
        private static readonly int HeadFromWorld = Shader.PropertyToID("_UBGroomWardrobeHeadFromWorld");
        private static readonly int HasRadial = Shader.PropertyToID("_UBGroomWardrobeHasRadial");
        private static readonly int TempleRange = Shader.PropertyToID("_UBGroomTempleRange");
        private static readonly int TempleLeft = Shader.PropertyToID("_UBGroomTempleLeft");
        private static readonly int TempleRight = Shader.PropertyToID("_UBGroomTempleRight");
        private static readonly int FitStart = Shader.PropertyToID("_UBGroomFitStart");
        private static readonly int Range = Shader.PropertyToID("_UBGroomWardrobeRange");
        private static readonly ConditionalWeakTable<Mesh, Dictionary<(int Head, int Neck, Matrix4x4 Anatomy), float>>
            HangingLengths = new();
        private static readonly ConditionalWeakTable<Mesh, Dictionary<Matrix4x4, (Vector4 Left, Vector4 Right)>>
            TempleSurfaces = new();
        private static readonly ConditionalWeakTable<Mesh, ContourGeometry> WardrobeGeometry = new();

        internal sealed class ContourGeometry
        {
            internal readonly Vector3[] Vertices;
            internal readonly int[][] Triangles;
            internal readonly string Fingerprint;

            internal ContourGeometry(Mesh mesh)
            {
                // The clearance contour only needs garment positions and triangle topology.
                Vertices = mesh.vertices;
                HashSet<int> invalidVertices = null;
                for (var index = 0; index < Vertices.Length; index++)
                {
                    if (BodyShapeFinite(Vertices[index])) continue;
                    (invalidVertices ??= []).Add(index);
                    Vertices[index] = Vector3.zero;
                }

                Triangles = new int[mesh.subMeshCount][];
                using var sha = CustomModels.CreateAssetSha256();
                using var stream = new CustomModels.FingerprintHashStream(sha);
                using var writer = new CustomModels.FingerprintWriter(stream);
                CharacterModelWriteVectors(writer, Vertices, null);
                writer.Write(Triangles.Length);
                for (var slot = 0; slot < Triangles.Length; slot++)
                {
                    var indices = mesh.GetTopology(slot) == MeshTopology.Triangles ? mesh.GetTriangles(slot) : [];
                    if (invalidVertices != null)
                    {
                        // Native clothing clones may contain points that do not form a drawable surface.
                        var kept = 0;
                        for (var index = 0; index < indices.Length; index += 3)
                        {
                            if (invalidVertices.Contains(indices[index]) || invalidVertices.Contains(indices[index + 1]) ||
                                invalidVertices.Contains(indices[index + 2])) continue;
                            indices[kept++] = indices[index];
                            indices[kept++] = indices[index + 1];
                            indices[kept++] = indices[index + 2];
                        }

                        Array.Resize(ref indices, kept);
                    }

                    Triangles[slot] = indices;
                    CharacterModelWriteInts(writer, indices);
                }

                writer.Flush();
                sha.TransformFinalBlock([], 0, 0);
                Fingerprint = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        internal static ContourGeometry ReadContourGeometry(Mesh mesh) => WardrobeGeometry.GetValue(mesh,
            static sourceMesh => ReadNativeRestMesh(sourceMesh, static readable => new ContourGeometry(readable)));

        private readonly MaterialPropertyBlock _properties = new();
        private readonly List<Material> _materials = [];
        private readonly HashSet<string> _profileKeys = new(StringComparer.Ordinal);
        private Texture2D _profile;
        private (SkinnedMeshRenderer Renderer, Mesh Mesh, int Level)[] _wardrobe = [];
        private (SkinnedMeshRenderer Renderer, Mesh Mesh, Transform[] Bones, bool Beard)[] _groom = [];
        private Mesh _templeSource;
        private (Vector4 Left, Vector4 Right) _temple;
        private Transform _chest;
        private Transform _head;
        private Matrix4x4 _chestToField;
        private Matrix4x4 _headToAnatomy;
        private float _hangingLength;
        private float _beardFitStart;

        internal void Refresh(GraphicsCharacter graphics, LOD[] levels, List<CharacterModelSkin> skins,
            Matrix4x4 headToAnatomy, float lipHeight)
        {
            var groom = GroomRenderers(graphics.ShapeSkinnedMeshRenderersPerBodySlot)
                .Where(part => SupportsClearance(part.Renderer, part.Beard))
                .Select(part =>
                {
                    var skin = skins.Find(candidate => candidate.Renderer == part.Renderer);
                    return (part.Renderer, Mesh: skin?.RestMesh ?? part.Renderer.sharedMesh, Bones: skin?.RestBones,
                        part.Beard);
                }).ToArray();
            var hasTorso = graphics.RulesetCharacter is not RulesetCharacterHero hero ||
                           hero.CharacterInventory?.InventorySlotsByName.Values.Any(slot =>
                               slot.EquipedItem?.ItemDefinition.SlotTypes.Contains(EquipmentDefinitions.SlotTypeTorso)
                               == true) == true;
            var wardrobe = hasTorso && SystemInfo.SupportsTextureFormat(TextureFormat.RFloat)
                ? CharacterPartRenderers(graphics.ArmorSkinnedMeshRenderersPerBodySlot, BodyPart.Body)
                .Where(renderer => renderer && renderer.sharedMesh)
                .Select(renderer => (Renderer: renderer, Mesh: renderer.sharedMesh, Level: Detail(renderer))).ToArray()
                : [];
            var sameWardrobe = _wardrobe.SequenceEqual(wardrobe);
            var face = groom.Any(part => !part.Beard) ? FacialAgeRenderers(graphics) : Enumerable.Empty<SkinnedMeshRenderer>();
            var head = face.FirstOrDefault(renderer => Detail(renderer) == 0) ?? face.FirstOrDefault();
            var headMesh = head ? head.sharedMesh : null;
            var sameTemple = _templeSource == headMesh && _headToAnatomy == headToAnatomy;
            if (groom.Length == 0)
            {
                DetachGroom();
                _templeSource = null;
                _temple = default;
                if (!sameWardrobe) ReleaseProfile();
                return;
            }
            var beardFitStart = Mathf.Min(-3.6f, lipHeight - .62f);
            var sameGroom = _groom.SequenceEqual(groom) && _headToAnatomy == headToAnatomy &&
                           _beardFitStart == beardFitStart;
            if (sameWardrobe && sameGroom && sameTemple) return;
            DetachGroom();
            _groom = groom;
            _headToAnatomy = headToAnatomy;
            _beardFitStart = beardFitStart;
            MeasureGroom();
            if (!_head && graphics.Animator && graphics.Animator.isHuman)
                _head = graphics.Animator.GetBoneTransform(HumanBodyBones.Head);
            if (!sameTemple)
            {
                _templeSource = headMesh;
                _temple = head ? MeasureTempleSurface(head) : default;
            }
            if (!sameWardrobe)
            {
                ReleaseProfile();
                _wardrobe = wardrobe;
                if (wardrobe.Length != 0) BuildWardrobeProfile(graphics);
            }
            Apply(true);

            int Detail(Renderer renderer) => Array.FindIndex(levels, level => level.renderers.Contains(renderer));
        }

        private (Vector4 Left, Vector4 Right) MeasureTempleSurface(SkinnedMeshRenderer head)
        {
            var mesh = head.sharedMesh;
            var rest = ReadBodyShapeRest(mesh);
            var index = Array.IndexOf(head.bones, _head);
            if (index < 0 || index >= rest.BindPoses.Length) return default;
            var frame = _headToAnatomy * rest.BindPoses[index];
            var profiles = TempleSurfaces.GetOrCreateValue(mesh);
            if (profiles.TryGetValue(frame, out var profile)) return profile;

            var inverse = frame.inverse;
            var across = ((Vector3)frame.GetRow(0)).normalized;
            const float sampleWidth = 2.75f;
            const float reach = .025f;
            var region = new Bounds(inverse.MultiplyPoint3x4(new Vector3(-sampleWidth, TempleBounds.x, TempleBounds.z)),
                Vector3.zero);
            for (var corner = 0; corner < 8; corner++)
            {
                var x = (corner & 4) == 0 ? -sampleWidth : sampleWidth;
                var y = (corner & 2) == 0 ? TempleBounds.x : TempleBounds.y;
                var z = (corner & 1) == 0 ? TempleBounds.z : TempleBounds.w;
                region.Encapsulate(inverse.MultiplyPoint3x4(new Vector3(x, y, z)));
            }
            var surface = new ContactSurface(rest.Vertices, SurfaceTriangles(mesh, head, true), reach, region);
            profile = (SampleSide(-1f), SampleSide(1f));
            profiles.Add(frame, profile);
            return profile;

            Vector4 SampleSide(float side)
            {
                var outward = across * side;
                var result = Vector4.zero;
                for (var corner = 0; corner < 4; corner++)
                {
                    var y = corner < 2 ? TempleBounds.x : TempleBounds.y;
                    var z = (corner & 1) == 0 ? TempleBounds.z : TempleBounds.w;
                    var point = inverse.MultiplyPoint3x4(new Vector3(sampleWidth * side, y, z));
                    if (!surface.ProjectOutermost(point, outward, reach, out var gap) ||
                        surface.ProjectBehind(point, outward, gap, .022f, false, out var back) &&
                        back - gap <= .012f) return Vector4.zero;
                    result[corner] = side * frame.MultiplyPoint3x4(point - outward * gap).x;
                }
                return result;
            }
        }

        private void MeasureGroom()
        {
            _hangingLength = 0f;
            foreach (var (renderer, mesh, restBones, beard) in _groom)
            {
                if (!renderer || !mesh) continue;
                var bones = restBones ?? renderer.bones;
                var head = Array.FindIndex(bones, bone => bone && bone.name == "Bip001 Head");
                if (head < 0) continue;

                if (!_head) _head = bones[head];
                if (beard) continue;

                var neck = Array.FindIndex(bones, bone => bone && bone.name == "Bip001 Neck");
                // A lower detail can omit the hanging locks present in the same hairstyle.
                _hangingLength = Mathf.Max(_hangingLength, MeasureHangingLength(mesh, head, neck));
            }
        }

        private float MeasureHangingLength(Mesh mesh, int head, int neck)
        {
            var rest = ReadBodyShapeRest(mesh);
            if (head < 0 || head >= rest.BindPoses.Length) return 0f;
            var lengths = HangingLengths.GetOrCreateValue(mesh);
            var key = (head, neck, _headToAnatomy);
            if (lengths.TryGetValue(key, out var length)) return length;
            var frame = _headToAnatomy * rest.BindPoses[head];
            var neckHeight = neck >= 0 && neck < rest.BindPoses.Length
                ? frame.MultiplyPoint3x4(rest.BindPoses[neck].inverse.GetColumn(3)).y
                : -6.7f;
            var points = rest.Vertices.Select(frame.MultiplyPoint3x4).ToArray();
            var triangles = rest.Triangles;
            var back = 0f;
            var belowNeck = 0f;
            for (var index = 0; index < triangles.Length; index += 3)
            {
                var a = points[triangles[index]];
                var b = points[triangles[index + 1]];
                var c = points[triangles[index + 2]];
                var center = (a + b + c) / 3f;
                if (center.z >= -2.8f) continue;
                var area = Vector3.Cross(b - a, c - a).magnitude;
                back += area;
                belowNeck += area * ContactFade(neckHeight + .35f, neckHeight - .65f, center.y);
            }
            length = back > 0f ? ContactFade(.112f, .18f, belowNeck / back) : 0f;
            lengths.Add(key, length);
            return length;
        }

        private void BuildWardrobeProfile(GraphicsCharacter graphics)
        {
            var wardrobe = _wardrobe;
            var source = wardrobe[0].Renderer;
            var bones = source.bones;
            var bind = wardrobe[0].Mesh.bindposes;
            var neck = Array.FindIndex(bones, bone => bone && bone.name == "Bip001 Neck");
            var chest = Array.FindIndex(bones, bone => bone && bone.name == "Bip001 Spine2");
            if (chest < 0) chest = neck;
            if (chest < 0 || chest >= bind.Length) return;

            // Use the equipped mesh's bind pose to avoid baking the current idle pose into the contour.
            var fieldToMesh = source.transform.worldToLocalMatrix * graphics.transform.localToWorldMatrix;
            var neckInMesh = neck >= 0 && neck < bind.Length
                ? (Vector3)bind[neck].inverse.GetColumn(3)
                : BindNeckFromSkeleton(bones[chest], bind[chest]);
            fieldToMesh.SetColumn(3, new Vector4(neckInMesh.x, neckInMesh.y, neckInMesh.z, 1f));
            _chestToField = fieldToMesh.inverse * bind[chest].inverse;
            _chest = bones[chest];
            // The simplified equipment can lose the collar's side faces. All hair detail
            // levels use the same outline to keep the contact and silhouette continuous.
            var detail = wardrobe.Where(row => row.Level >= 0).Select(row => row.Level).DefaultIfEmpty(-1).Min();
            var sections = new List<(ContourGeometry Geometry, Matrix4x4 ToField, int[] Slots)>();
            var sectionKeys = new List<string>();
            foreach (var (renderer, mesh, level) in wardrobe)
            {
                if (level >= 0 && level != detail) continue;
                var index = Array.IndexOf(renderer.bones, _chest);
                if (index < 0) continue;
                var bindPoses = mesh.bindposes;
                if (index >= bindPoses.Length) continue;
                var slots = SurfaceSubMeshes(mesh, renderer, false);
                if (slots.Length == 0) continue;
                var geometry = ReadContourGeometry(mesh);
                if (slots.All(slot => geometry.Triangles[slot].Length == 0)) continue;
                var field = _chestToField * bindPoses[index];
                var coordinates = new int[16];
                // World-to-local roundoff can differ when the preview turns. Project each
                // cached outline from the same field, at a precision of ten micrometres.
                for (var element = 0; element < coordinates.Length; element++)
                {
                    coordinates[element] = Mathf.RoundToInt(field[element] * 100000f);
                    field[element] = coordinates[element] * .00001f;
                }
                sections.Add((geometry, field, slots));
                sectionKeys.Add($"{geometry.Fingerprint}:{string.Join(",", slots)}:{string.Join(",", coordinates)}");
            }
            if (sections.Count == 0) return;
            var key = GroomWardrobeProfileKeyPrefix + "5:" + string.Join("|", sectionKeys);
            var data = CharacterModelPresentation.RetainSourceData(_profileKeys, key, () => BuildProfile(sections), null);
            _profile = (Texture2D)data[0];

            static Vector3 BindNeckFromSkeleton(Transform chestBone, Matrix4x4 chestBind)
            {
                var neckBone = chestBone.GetComponentsInChildren<Transform>(true)
                    .FirstOrDefault(bone => bone.name == "Bip001 Neck");
                var inChest = neckBone ? chestBone.InverseTransformPoint(neckBone.position) : Vector3.zero;
                return chestBind.inverse.MultiplyPoint3x4(inChest);
            }
        }

        private bool SupportsClearance(SkinnedMeshRenderer renderer, bool beard)
        {
            renderer.GetSharedMaterials(_materials);
            var property = beard ? BeardMode : Enabled;
            return _materials.Any(material => material && material.HasProperty(property));
        }

        private static UnityEngine.Object[] BuildProfile(List<(ContourGeometry Geometry, Matrix4x4 ToField, int[] Slots)> sections)
        {
            var back = new float[Columns * Rows];
            var front = new float[Columns * Rows];
            var radial = SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat) ? new float[Columns * Rows] : null;
            foreach (var (geometry, toField, slots) in sections)
            {
                var vertices = geometry.Vertices.Select(toField.MultiplyPoint3x4).ToArray();
                var indices = slots.SelectMany(slot => geometry.Triangles[slot]).ToArray();
                for (var index = 0; index < indices.Length; index += 3)
                {
                    var a = vertices[indices[index]];
                    var b = vertices[indices[index + 1]];
                    var c = vertices[indices[index + 2]];
                    var first = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.y, b.y, c.y) - Bottom) / RowHeight));
                    var last = Mathf.Min(Rows - 1, Mathf.FloorToInt((Mathf.Max(a.y, b.y, c.y) - Bottom) / RowHeight));
                    for (var y = first; y <= last; y++)
                    {
                        var height = Bottom + y * RowHeight;
                        var start = Vector2.zero;
                        var end = Vector2.zero;
                        var intersections = 0;
                        Intersect(a, b, height, ref start, ref end, ref intersections);
                        Intersect(b, c, height, ref start, ref end, ref intersections);
                        Intersect(c, a, height, ref start, ref end, ref intersections);
                        if (intersections != 2) continue;
                        TraceContour(start, end, y, back, front);
                        if (radial != null) TraceRadialContour(start, end, y, radial);
                    }
                }
            }
            return [CreateContourTexture(SmoothContour(back), front, radial)];

            static float Column(float side) => (side + BackHalfWidth) / BackColumnWidth - .5f;

            static void TraceContour(Vector2 start, Vector2 end, int row, float[] negative, float[] positive)
            {
                var width = end.x - start.x;
                if (Mathf.Abs(width) <= 1e-6f) return;
                var first = Mathf.Max(0, Mathf.CeilToInt(Column(Mathf.Min(start.x, end.x))));
                var last = Mathf.Min(Columns - 1, Mathf.FloorToInt(Column(Mathf.Max(start.x, end.x))));
                for (var column = first; column <= last; column++)
                {
                    var at = (column + .5f) * BackColumnWidth - BackHalfWidth;
                    var depth = Mathf.LerpUnclamped(start.y, end.y, (at - start.x) / width);
                    var pixel = row * Columns + column;
                    negative[pixel] = Mathf.Max(negative[pixel], -depth);
                    positive[pixel] = Mathf.Max(positive[pixel], depth);
                }
            }

            static void TraceRadialContour(Vector2 start, Vector2 end, int row, float[] radii)
            {
                var first = Mathf.Atan2(start.y, start.x) * Columns / Turn;
                var last = Mathf.Atan2(end.y, end.x) * Columns / Turn;
                if (last - first > Columns / 2f) last -= Columns;
                else if (first - last > Columns / 2f) last += Columns;
                var edge = end - start;
                var intercept = Cross(start, edge);
                var segmentStart = Mathf.CeilToInt(Mathf.Min(first, last));
                var segmentEnd = Mathf.FloorToInt(Mathf.Max(first, last));
                for (var angle = segmentStart; angle <= segmentEnd; angle++)
                {
                    var column = WrapColumn(angle);
                    var denominator = Cross(RadialDirections[column], edge);
                    if (Mathf.Abs(denominator) <= 1e-7f) continue;
                    var pixel = row * Columns + column;
                    radii[pixel] = Mathf.Max(radii[pixel], intercept / denominator);
                }

                static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
            }

            static void Intersect(Vector3 a, Vector3 b, float height, ref Vector2 first, ref Vector2 last, ref int count)
            {
                if ((a.y > height) == (b.y > height)) return;
                var point = Vector3.LerpUnclamped(a, b, (height - a.y) / (b.y - a.y));
                var slice = new Vector2(point.x, point.z);
                if (count++ == 0) first = slice;
                else last = slice;
            }
        }

        private static Texture2D CreateContourTexture(float[] back, float[] front, float[] radial)
        {
            var format = TextureFormat.RFloat;
            var values = back;
            var useRadial = radial != null;
            if (useRadial || SystemInfo.SupportsTextureFormat(TextureFormat.RGFloat))
            {
                format = useRadial ? TextureFormat.RGBAFloat : TextureFormat.RGFloat;
                var stride = useRadial ? 4 : 2;
                // Shoulder motion widens the posed front contour around the collar.
                SmoothContour(front, 4, .003f);
                if (useRadial) SmoothContour(radial, 2, .006f, wrap: true);
                values = new float[back.Length * stride];
                for (var index = 0; index < back.Length; index++)
                {
                    var pixel = index * stride;
                    values[pixel] = back[index];
                    values[pixel + 1] = front[index];
                    if (useRadial) values[pixel + 2] = radial[index];
                }
            }

            var texture = new Texture2D(Columns, Rows, format, false, true)
            {
                name = "Groom equipment contours",
                filterMode = FilterMode.Bilinear,
                wrapModeU = useRadial ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                wrapModeV = TextureWrapMode.Clamp
            };
            try
            {
                texture.SetPixelData(values, 0);
                texture.Apply(false);
                return texture;
            }
            catch
            {
                UnityEngine.Object.Destroy(texture);
                throw;
            }
        }

        private static int WrapColumn(int column) => (column + Columns) % Columns;

        private static float[] SmoothContour(float[] contour, int radius = 2, float falloff = .008f,
            bool wrap = false)
        {
            var vertical = new float[contour.Length];
            for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
            {
                var furthest = 0f;
                for (var y = Mathf.Max(0, row - 2); y <= Mathf.Min(Rows - 1, row + 2); y++)
                    furthest = Mathf.Max(furthest, contour[y * Columns + column] - Mathf.Abs(y - row) * RowHeight * .8f);
                vertical[row * Columns + column] = furthest;
            }

            // Expand the contour in height and width before smoothing adjacent columns.
            var expanded = new float[contour.Length];
            for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
            {
                var furthest = 0f;
                var start = row * Columns;
                for (var offset = -radius; offset <= radius; offset++)
                {
                    var depth = vertical[start + Index(column + offset)] - Mathf.Abs(offset) * falloff;
                    furthest = Mathf.Max(furthest, depth);
                }
                expanded[start + column] = furthest;
            }
            for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
            {
                var start = row * Columns;
                contour[start + column] = .25f * expanded[start + Index(column - 1)] +
                                           .5f * expanded[start + column] +
                                           .25f * expanded[start + Index(column + 1)];
            }
            return contour;

            int Index(int column) => wrap ? WrapColumn(column) : Mathf.Clamp(column, 0, Columns - 1);
        }

        internal void Apply(bool initializing = false)
        {
            var contour = _chest ? _profile : null;
            var hasTemple = _temple.Left != Vector4.zero || _temple.Right != Vector4.zero;
            if (!contour && !hasTemple) return;

            if (!_head || !initializing && !_groom.Any(part =>
                    part.Renderer && part.Renderer.enabled && part.Renderer.isVisible)) return;

            var fromWorld = contour ? _chestToField * _chest.worldToLocalMatrix : Matrix4x4.identity;
            var toWorld = contour ? fromWorld.inverse : Matrix4x4.identity;
            var anatomy = _headToAnatomy * _head.worldToLocalMatrix;
            foreach (var (renderer, _, _, beard) in _groom)
            {
                if (!renderer || !renderer.enabled || !initializing && !renderer.isVisible) continue;
                Write(renderer, contour, beard, fromWorld, toWorld, anatomy, hasTemple && !beard);
            }
        }

        private void Write(SkinnedMeshRenderer renderer, Texture2D profile, bool beard = false, Matrix4x4 fromWorld = default,
            Matrix4x4 toWorld = default, Matrix4x4 anatomy = default, bool fitTemple = false)
        {
            renderer.GetSharedMaterials(_materials);
            renderer.GetPropertyBlock(_properties);
            WriteProperties();
            renderer.SetPropertyBlock(_properties);
            for (var slot = 0; slot < _materials.Count; slot++)
            {
                var material = _materials[slot];
                if (!material || !material.HasProperty(Enabled)) continue;
                renderer.GetPropertyBlock(_properties, slot);
                if (_properties.isEmpty) continue;
                WriteProperties();
                renderer.SetPropertyBlock(_properties, slot);
            }

            void WriteProperties()
            {
                _properties.SetFloat(Enabled, profile ? 1f : 0f);
                _properties.SetFloat(BeardMode, beard ? 1f : 0f);
                _properties.SetVector(TempleLeft, fitTemple ? _temple.Left : Vector4.zero);
                _properties.SetVector(TempleRight, fitTemple ? _temple.Right : Vector4.zero);
                _properties.SetVector(TempleRange, TempleBounds);
                _properties.SetMatrix(HeadFromWorld, anatomy);
                _properties.SetTexture(Profile, profile ? profile : Texture2D.blackTexture);
                if (!profile) return;
                _properties.SetFloat(HasRadial, !beard && profile.format == TextureFormat.RGBAFloat ? 1f : 0f);
                _properties.SetVector(ProfileGrid, new Vector4(1f / profile.width, 1f / profile.height, profile.width, profile.height));
                _properties.SetMatrix(FromWorld, fromWorld);
                _properties.SetMatrix(ToWorld, toWorld);
                _properties.SetFloat(FitStart, beard ? _beardFitStart : HairFitStart);
                _properties.SetVector(Range, new Vector4(Bottom, Top, BackHalfWidth, _hangingLength));
            }
        }

        internal void DetachGroom()
        {
            if (_profile || _temple.Left != Vector4.zero || _temple.Right != Vector4.zero)
                foreach (var (renderer, _, _, _) in _groom)
                    if (renderer) Write(renderer, null);
            _groom = [];
            _head = null;
        }

        private void ReleaseProfile()
        {
            CharacterModelPresentation.ReleaseSourceData(_profileKeys);
            _profile = null;
            _wardrobe = [];
            _chest = null;
        }

        public void Dispose()
        {
            DetachGroom();
            ReleaseProfile();
            _templeSource = null;
            _temple = default;
            _materials.Clear();
            _properties.Clear();
        }
    }

    private static float ContactFade(float edge, float full, float value) =>
        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(edge, full, value));

    private static float UpperLipContact(Vector3 point, Vector4 landmarks)
    {
        return ContactFade(landmarks.y - .24f, landmarks.y + .05f, point.y) *
               ContactFade(landmarks.x + .18f, landmarks.x - .04f, point.y) *
               ContactFade(landmarks.w * 1.32f, landmarks.w * .86f, Mathf.Abs(point.x)) *
               ContactFade(-.23f, .19f, point.z);
    }

    private static float ChinContact(Vector3 point, Vector4 landmarks) =>
        ContactFade(landmarks.y - .32f, landmarks.y - .67f, point.y) *
        ContactFade(landmarks.y - 2.5f, landmarks.y - 1.45f, point.y) *
        ContactFade(landmarks.w * 1.6f, landmarks.w * .9f, Mathf.Abs(point.x)) *
        ContactFade(.10f, .48f, point.z);

    private sealed class GroomContactGeometry(Vector3[] vertices, Vector3[] contact, Vector3[] normals,
        Vector4[] tangents, int[] triangles, Vector2[] uv, int uvDimension,
        (Vector3[] Vertices, Vector3[] Normals, Vector4[] Tangents)? beforeBake)
    {
        internal Vector3[] Vertices = vertices;
        internal BoneWeight[] Weights;
        internal readonly Vector3[] Contact = contact;
        internal readonly Vector3[] Normals = normals;
        internal readonly Vector4[] Tangents = tangents;
        internal readonly int[] Triangles = triangles;
        internal readonly (Vector3[] Vertices, Vector3[] Normals, Vector4[] Tangents)? BeforeBake = beforeBake;
        internal Vector2[] Uv = uv;
        internal readonly int UvDimension = uvDimension;
    }

    private sealed class SurfaceContactWorkspace(int vertices, int edgeEstimate) : IDisposable
    {
        private const int Capacity = 2;
        private static readonly Stack<SurfaceContactWorkspace> Available = new(Capacity);

        internal readonly Dictionary<Vector3Int, int> Representatives = new(vertices);
        internal readonly Dictionary<(int First, int Last), int> Edges = new(edgeEstimate);
        internal float[] Support = [];
        internal float[] Previous;
        internal float[] EdgeWeights;
        internal float[] Shift;
        internal float[] Neighbours;
        internal Vector3[] FirstOffsets;
        internal Vector3[] SecondOffsets;
        internal readonly Dictionary<Vector3, (float Front, float Back)> Projections = new();
        internal readonly Dictionary<Vector3, int> ExactRepresentatives = new();
        internal float[] UpperCorrection = [], LowerCorrection, EasedCorrection;
        internal bool[] SampledSkin;
        internal int[] WardrobeWelds;
        internal readonly ContactSurface NeutralGarment = new([], [], WardrobeReach);
        internal readonly ContactSurface EndpointGarment = new([], [], WardrobeReach);
        private Vector3[] _projectedGarment = [];

        internal static SurfaceContactWorkspace Rent(int vertices, int edgeEstimate)
        {
            lock (Available)
                if (Available.Count != 0) return Available.Pop();
            return new SurfaceContactWorkspace(vertices, edgeEstimate);
        }

        internal void PrepareWardrobeFit(int count)
        {
            if (count > UpperCorrection.Length)
            {
                var size = Mathf.NextPowerOfTwo(count);
                UpperCorrection = new float[size];
                LowerCorrection = new float[size];
                EasedCorrection = new float[size];
                SampledSkin = new bool[size];
                WardrobeWelds = new int[size];
                return;
            }
            Array.Clear(UpperCorrection, 0, count);
            Array.Clear(LowerCorrection, 0, count);
        }

        internal Vector3[] ProjectedGarment(int count)
        {
            if (count > _projectedGarment.Length) _projectedGarment = new Vector3[Mathf.NextPowerOfTwo(count)];
            return _projectedGarment;
        }

        internal void PrepareEarFit(int count)
        {
            Projections.Clear();
            if (count <= Support.Length) return;
            var size = Mathf.NextPowerOfTwo(count);
            Support = new float[size];
            Previous = new float[size];
            EdgeWeights = new float[size];
            Shift = new float[size];
            Neighbours = new float[size];
            FirstOffsets = new Vector3[size];
            SecondOffsets = new Vector3[size];
        }

        public void Dispose()
        {
            lock (Available)
                if (Available.Count < Capacity) Available.Push(this);
        }
    }

    private sealed class BeardContactRig(BoneWeight[] beard, BoneWeight[] skin, int[] palette)
    {
        internal readonly BoneWeight[] Beard = beard;
        internal readonly BoneWeight[] Skin = skin;
        internal readonly int[] Palette = palette;
    }

    private static int[] BeardContactPalette(Matrix4x4[] beardPoses, Transform[] beardBones,
        Matrix4x4[] skinPoses, Transform[] skinBones, Matrix4x4 toSkin)
    {
        if (skinPoses.Length != skinBones.Length || beardPoses.Length != beardBones.Length) return null;

        var compatible = new Dictionary<Transform, int>();
        for (var bone = 0; bone < skinBones.Length; bone++)
        {
            var transform = skinBones[bone];
            if (!transform) continue;
            var index = Array.IndexOf(beardBones, transform);
            if (index < 0) continue;
            var mapped = skinPoses[bone] * toSkin;
            var target = beardPoses[index];
            if ((mapped.GetColumn(3) - target.GetColumn(3)).sqrMagnitude > .002f * .002f) continue;
            if (Enumerable.Range(0, 3).Any(column =>
                    (mapped.GetColumn(column) - target.GetColumn(column)).sqrMagnitude > .02f * .02f)) continue;
            compatible[transform] = index;
        }
        if (compatible.Count == 0) return null;
        var palette = new int[skinBones.Length];
        for (var index = 0; index < skinBones.Length; index++)
        {
            // A beard may bind a lip bone differently from the skin. Use the nearest
            // compatible ancestor in its palette to follow the face without that offset.
            var bone = skinBones[index];
            while (bone && !compatible.ContainsKey(bone)) bone = bone.parent;
            palette[index] = bone ? compatible[bone] : -1;
        }
        return palette;
    }

    private static BeardContactRig CaptureBeardContactRig(Mesh beard, BodyShapeRest skin, int[] palette)
    {
        if (palette == null || !beard.isReadable) return null;
        foreach (var count in beard.GetBonesPerVertex())
            if (count is < 1 or > 4) return null;
        var weights = beard.boneWeights;
        return weights.Length == beard.vertexCount ? new BeardContactRig(weights, skin.Weights, palette) : null;
    }

    private static GroomContactGeometry CaptureGroomContactGeometry(Mesh source,
        (int Channel, float Weight, bool Bake)[] weights, bool hasCutout)
    {
        if (!source.isReadable && !CanCopyBlendShapeFrames(source)) return null;
        var cached = BodyShapeRestCache.TryGetValue(source, out var rest);
        var (vertices, normals, tangents, triangles) = cached
            ? (rest.Vertices, rest.Normals, rest.Tangents, rest.Triangles)
            : ReadNativeRestMesh(source, mesh => (mesh.vertices, mesh.normals, mesh.tangents, mesh.triangles));
        if (triangles.Length == 0 || vertices.Length != normals.Length) return null;
        var contact = weights.Length == 0 ? vertices : (Vector3[])vertices.Clone();
        var bakeFit = weights.Any(shape => shape.Bake);
        (Vector3[] Vertices, Vector3[] Normals, Vector4[] Tangents)? beforeBake = bakeFit
            ? (vertices, normals, tangents)
            : null;
        // The fit replaces vertex positions and edits the shading channels in place.
        // Cached positions and the pre-bake frames can be shared until a bake edits them.
        if (bakeFit) vertices = (Vector3[])vertices.Clone();
        if (bakeFit || cached)
        {
            normals = (Vector3[])normals.Clone();
            tangents = (Vector4[])tangents.Clone();
        }
        if (weights.Length != 0)
        {
            var delta = new Vector3[vertices.Length];
            var normalDelta = bakeFit ? new Vector3[vertices.Length] : null;
            var tangentDelta = bakeFit && tangents.Length == vertices.Length ? new Vector3[vertices.Length] : null;
            foreach (var (channel, weight, bake) in weights)
            {
                var (first, second, factor) = BlendShapeFrameSample(source, channel, weight);
                if (!BodyShapeFinite(factor)) return null;
                Accumulate(first, 1f - factor);
                Accumulate(second, factor);

                void Accumulate(int frame, float amount)
                {
                    if (frame < 0 || amount == 0f) return;
                    source.GetBlendShapeFrameVertices(channel, frame, delta, bake ? normalDelta : null,
                        bake ? tangentDelta : null);
                    for (var index = 0; index < vertices.Length; index++)
                    {
                        var shift = delta[index] * amount;
                        contact[index] += shift;
                        if (!bake) continue;
                        vertices[index] += shift;
                        normals[index] += normalDelta[index] * amount;
                        if (tangentDelta == null) continue;
                        var tangent = (Vector3)tangents[index] + tangentDelta[index] * amount;
                        tangents[index] = new Vector4(tangent.x, tangent.y, tangent.z, tangents[index].w);
                    }
                }
            }
        }
        var uvDimension = hasCutout && source.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0)
            ? source.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord0)
            : 0;
        var uv = uvDimension is >= 2 and <= 4 ? ReadNativeRestMesh(source, mesh => mesh.uv) : null;
        return new GroomContactGeometry(vertices, contact, normals, tangents, triangles, uv, uvDimension, beforeBake);
    }

    private static (Vector3[] Contact, Vector3[] RestPoints) LimitInheritedGroomFit(GroomContactGeometry geometry, Matrix4x4 toSkin,
        (Vector3[] Vertices, Vector3[] Normals, Vector4[] Tangents) before, SurfaceContactWorkspace workspace,
        ContactSurface beardSurface, Matrix4x4 anatomy, Vector4 landmarks, CancellationToken cancellation)
    {
        const float maximumMovement = .014f;
        var baked = geometry.Vertices;
        var contact = geometry.Contact;
        var displacements = new Vector3[baked.Length];
        var rest = new Vector3[baked.Length];
        var morphed = new Vector3[baked.Length];
        for (var index = 0; index < baked.Length; index++)
        {
            var displacement = baked[index] - before.Vertices[index];
            displacements[index] = displacement;
            rest[index] = toSkin.MultiplyPoint3x4(before.Vertices[index]);
            morphed[index] = toSkin.MultiplyPoint3x4(contact[index] - displacement);
        }
        var groups = WeldContactVertices(morphed, out var primary, workspace.Representatives);
        var translations = beardSurface == null ? null : AttachedLipTranslations();
        var offsets = new Vector3[baked.Length];
        foreach (var vertex in primary.Values)
        {
            var displacement = displacements[vertex] - (translations?[vertex] ?? Vector3.zero);
            var length = toSkin.MultiplyVector(displacement).magnitude;
            offsets[vertex] = length > maximumMovement ? displacement * (maximumMovement / length) : displacement;
        }
        // Validate an inherited low-detail morph against both of its original surfaces.
        LimitSurfaceOffsets(morphed, geometry.Triangles, groups, offsets, toSkin, rest, cancellation: cancellation);
        cancellation.ThrowIfCancellationRequested();
        for (var index = 0; index < baked.Length; index++)
        {
            var group = groups[index];
            var offset = offsets[group] + (translations?[group] ?? Vector3.zero);
            var requested = displacements[index];
            if (offset.Equals(requested)) continue;
            baked[index] = before.Vertices[index] + offset;
            contact[index] += offset - requested;
            var lengthSquared = requested.sqrMagnitude;
            var retain = lengthSquared > 1e-12f ? Mathf.Clamp01(Vector3.Dot(offset, requested) / lengthSquared) : 0f;
            var normal = Vector3.Lerp(before.Normals[index], geometry.Normals[index], retain).normalized;
            geometry.Normals[index] = normal != Vector3.zero ? normal : before.Normals[index];
            if (geometry.Tangents.Length != baked.Length) continue;
            var initial = before.Tangents[index];
            var tangent = Vector3.Lerp(initial, geometry.Tangents[index], retain).normalized;
            geometry.Tangents[index] = tangent != Vector3.zero
                ? new Vector4(tangent.x, tangent.y, tangent.z, initial.w)
                : initial;
        }
        return (morphed, rest);

        Vector3[] AttachedLipTranslations()
        {
            const float minimumRetreat = .004f;
            var forward = ((Vector3)anatomy.GetRow(2)).normalized;
            var meshForward = toSkin.transpose.MultiplyVector(forward);
            // A component cannot retreat by this amount if none of its vertices does.
            if (!primary.Values.Any(vertex => Vector3.Dot(displacements[vertex], meshForward) < -minimumRetreat))
                return null;

            Vector3[] lipTranslations = null;
            var fromSkin = toSkin.inverse;
            var edges = BodyShapeEdges(geometry.Triangles, groups, workspace.Edges);
            foreach (var component in GroomSurfaceComponents(baked.Length, primary.Values, edges.Keys))
            {
                cancellation.ThrowIfCancellationRequested();
                if (component.Length < 3) continue;
                var fitsLipRegion = true;
                var movement = Vector3.zero;
                foreach (var vertex in component)
                {
                    var local = anatomy.MultiplyPoint3x4(toSkin.MultiplyPoint3x4(contact[vertex]));
                    if (local.y < landmarks.y - .38f || local.y > landmarks.x + .24f ||
                        Mathf.Abs(local.x) > landmarks.w * 1.72f || local.z < -.18f)
                    {
                        fitsLipRegion = false;
                        break;
                    }
                    movement += displacements[vertex];
                }
                if (!fitsLipRegion || Vector3.Dot(movement, meshForward) >= -minimumRetreat * component.Length)
                    continue;

                var supported = 0;
                foreach (var vertex in component)
                {
                    var point = toSkin.MultiplyPoint3x4(contact[vertex]);
                    var local = anatomy.MultiplyPoint3x4(point);
                    if (UpperLipContact(local, landmarks) >= .18f &&
                        beardSurface.Project(point, forward, out var gap, out var normal) &&
                        gap is >= -.009f and <= .011f && Vector3.Dot(normal, forward) >= .35f) supported++;
                }
                if (supported < 3 || supported * 2 < component.Length) continue;

                // The native morph seats this detached lip component. Limit its shape changes
                // without reducing the common translation, which does not change its triangles.
                movement = toSkin.MultiplyVector(movement / component.Length);
                var translation = fromSkin.MultiplyVector(Vector3.ClampMagnitude(movement, GroomContactReach));
                lipTranslations ??= new Vector3[baked.Length];
                foreach (var vertex in component) lipTranslations[vertex] = translation;
            }
            return lipTranslations;
        }
    }

    private static GroomContactGeometry FitGroomContact(GroomContactGeometry geometry, Matrix4x4 toSkin,
        ContactSurface surface, Matrix4x4 anatomy, Vector4 landmarks, bool beard, HashSet<int> clothRoots,
        GroomCutout cutout, BeardContactRig contactRig, bool shapeHairEnds, bool protectScalpCover,
        CancellationToken cancellation)
    {
        if (surface.IsEmpty) return null;
        cancellation.ThrowIfCancellationRequested();
        using var workspace = SurfaceContactWorkspace.Rent(geometry.Vertices.Length, geometry.Triangles.Length / 2);
        (Vector3[] Contact, Vector3[] RestPoints)? beforeInheritedFit = geometry.BeforeBake is { } beforeBake
            ? LimitInheritedGroomFit(geometry, toSkin, beforeBake, workspace, beard ? surface : null, anatomy,
                landmarks, cancellation)
            : null;
        var vertices = geometry.Vertices;
        var contact = geometry.Contact;
        var normals = geometry.Normals;
        var tangents = geometry.Tangents;
        var triangles = geometry.Triangles;
        var points = contact.Select(toSkin.MultiplyPoint3x4).ToArray();
        var restPoints = ReferenceEquals(contact, vertices) || contact.SequenceEqual(vertices)
            ? null : vertices.Select(toSkin.MultiplyPoint3x4).ToArray();
        // Keep duplicated vertices at texture seams together, including at nonzero morph weights.
        var groups = WeldContactVertices(contact, out var primary, workspace.Representatives);
        var movable = clothRoots == null ? null : Enumerable.Repeat(true, points.Length).ToArray();
        if (movable != null)
        {
            for (var index = 0; index < points.Length; index++)
                if (!clothRoots.Contains(index)) movable[groups[index]] = false;
        }
        var edges = BodyShapeEdges(triangles, groups, workspace.Edges);
        var offsets = new Vector3[points.Length];
        var directions = new Vector3[points.Length];
        var skinNormals = new Vector3[points.Length];
        var gaps = new float[points.Length];
        var exterior = new float[points.Length];
        var upperLip = beard ? new float[points.Length] : null;
        var beardRim = beard ? new bool[points.Length] : null;
        var scalpRim = beard ? null : new bool[points.Length];
        var scalpSupport = beard ? null : new float[points.Length];
        var chinInset = beard ? new float[points.Length] : null;
        var chinRegion = beard ? new float[points.Length] : null;
        var across = ((Vector3)anatomy.GetRow(0)).normalized;
        var up = ((Vector3)anatomy.GetRow(1)).normalized;
        var forward = ((Vector3)anatomy.GetRow(2)).normalized;
        var faceScale = 1f / ((Vector3)anatomy.GetRow(2)).magnitude;
        var inverse = toSkin.inverse;
        var toSkinNormals = inverse.transpose;
        var distance = Enumerable.Repeat(float.PositiveInfinity, points.Length).ToArray();
        var reach = beard ? .023f : .018f;
        foreach (var vertex in primary.Values)
        {
            if ((vertex & 255) == 0) cancellation.ThrowIfCancellationRequested();
            if (movable != null && !movable[vertex]) continue;
            var anatomyPoint = anatomy.MultiplyPoint3x4(points[vertex]);
            // At the mouth, a perpendicular ray can reach a nostril or the back of a lip.
            // Use the forward skin surface for nearby upper-lip cards, including closed bands.
            var lip = beard ? UpperLipContact(anatomyPoint, landmarks) : 0f;
            if (lip > 0f && surface.Project(points[vertex], forward, out var frontGap, out var frontNormal) &&
                frontGap > -.012f)
            {
                upperLip[vertex] = lip;
                directions[vertex] = forward;
                skinNormals[vertex] = frontNormal;
                gaps[vertex] = frontGap;
                continue;
            }
            if (!surface.Project(points[vertex], Vector3.zero, out var gap, out var normal)) continue;
            var local = anatomy.MultiplyPoint3x4(points[vertex] - normal * gap);
            if (!beard)
            {
                var scalp = ScalpInfluence(local);
                if (scalp == 0f && local.y <= .32f && (local.y <= -.38f || local.z >= -.42f)) continue;
                if (scalp > 0f)
                {
                    var outward = ScalpOutward(points[vertex]);
                    if (Vector3.Dot(normal, outward) >= .5f &&
                        surface.ProjectOutermost(points[vertex], outward, .016f, out var shellGap))
                    {
                        directions[vertex] = outward;
                        scalpSupport[vertex] = scalp;
                        skinNormals[vertex] = normal;
                        gaps[vertex] = shellGap;
                        continue;
                    }
                }
            }
            directions[vertex] = normal;
            skinNormals[vertex] = normal;
            gaps[vertex] = gap;
            if (beard) chinRegion[vertex] = ChinContact(anatomyPoint, landmarks);
        }
        for (var index = 0; index < normals.Length; index++)
        {
            var group = groups[index];
            var groomNormal = toSkinNormals.MultiplyVector(normals[index]).normalized;
            var facing = Vector3.Dot(groomNormal, skinNormals[group]);
            exterior[group] = Mathf.Max(exterior[group], Mathf.InverseLerp(.12f, .72f, facing));
        }
        foreach (var edge in edges)
        {
            var (first, last) = edge.Key;
            if (beard && edge.Value == 1)
            {
                beardRim[first] = beardRim[last] = true;
                SeatChinRim(first);
                SeatChinRim(last);
            }
            if (first == last || !IsAttachment(first) || !IsAttachment(last) ||
                Vector3.Dot(skinNormals[first], skinNormals[last]) < .5f) continue;
            // Closed hair caps can use the near-scalp band of their shell as an attachment.
            var scalp = !beard && Mathf.Max(Mathf.Abs(gaps[first]), Mathf.Abs(gaps[last])) < .006f;
            var rim = !beard && edge.Value == 1 && SeatsScalpRim(first) && SeatsScalpRim(last);
            if (rim) scalpRim[first] = scalpRim[last] = true;
            if (edge.Value != 1 && !scalp ||
                !rim && Mathf.Min(Mathf.Abs(gaps[first]), Mathf.Abs(gaps[last])) > (beard ? .011f : .008f)) continue;
            distance[first] = distance[last] = 0f;
        }
        var attachedEdges = edges.Keys.Where(edge => directions[edge.Item1] != Vector3.zero &&
                                                    directions[edge.Item2] != Vector3.zero)
            .Select(edge => (edge.Item1, edge.Item2, Length: Vector3.Distance(points[edge.Item1], points[edge.Item2])))
            .ToArray();
        var previous = new float[distance.Length];
        var previousInset = beard ? new float[distance.Length] : null;
        var hasAttachment = distance.Any(value => value == 0f);
        var hasChinRim = beard && chinInset.Any(value => value != 0f);
        for (var pass = 0; (hasAttachment || hasChinRim) && pass < 6; pass++)
        {
            Array.Copy(distance, previous, distance.Length);
            if (hasChinRim) Array.Copy(chinInset, previousInset, chinInset.Length);
            foreach (var (first, last, length) in attachedEdges)
            {
                if (previous[last] + length < reach)
                    distance[first] = Mathf.Min(distance[first], previous[last] + length);
                if (previous[first] + length < reach)
                    distance[last] = Mathf.Min(distance[last], previous[first] + length);
                if (!hasChinRim) continue;
                // Move the nearest card vertices with the rim so a thin root cannot fold back.
                SpreadChinInset(first, last, length);
                SpreadChinInset(last, first, length);
            }
        }
        foreach (var index in primary.Values)
        {
            var lip = upperLip?[index] ?? 0f;
            var chin = chinInset?[index] ?? 0f;
            var scalp = scalpSupport?[index] ?? 0f;
            if (distance[index] >= reach && lip == 0f && chin == 0f && scalp == 0f) continue;
            var falloff = Mathf.SmoothStep(0f, 1f, distance[index] / reach);
            var outside = exterior[index];
            // Seat the inner edge while giving the outward-facing strands room above the skin.
            // Away from the attachment, the groom keeps its authored thickness.
            var minimum = Mathf.Lerp(-.0007f, beard ? .0013f : .0009f, outside);
            var maximum = Mathf.Lerp(.0004f, beard ? .0037f : .003f, outside) +
                          falloff * (beard ? .009f : .008f);
            if (beard && beardRim[index] && distance[index] == 0f && lip == 0f && chin == 0f)
            {
                minimum = Mathf.Lerp(-.0008f, .0005f, outside);
                maximum = Mathf.Lerp(.0003f, .0018f, outside);
            }
            var gap = gaps[index];
            var amount = gap < minimum
                ? Mathf.Min(minimum - gap, .006f) * outside
                : -Mathf.Clamp(gap - maximum, 0f, beard ? .009f : .006f);
            amount *= 1f - falloff;
            if (scalp > 0f)
            {
                // The cap keeps its thickness. Seat its open rim while allowing
                // the outer surface enough room for skinning and animation.
                var rim = scalpRim[index];
                var local = anatomy.MultiplyPoint3x4(points[index]);
                var capClearance = ScalpCoverClearance(local);
                var lower = Mathf.Lerp(-.0007f, rim ? .0004f : capClearance, outside);
                var upper = rim ? Mathf.Lerp(.0005f, .0015f, outside) : Mathf.Lerp(.0012f, .0045f, outside);
                var attachment = rim ? 1f : (1f - falloff) * ContactFade(.011f, .006f, gap);
                var target = Mathf.Max(gap, lower) - attachment * Mathf.Max(0f, gap - upper);
                var adjustment = Mathf.Clamp(target - gap, -.008f, .006f);
                amount = Mathf.Lerp(amount, adjustment, scalp);
            }
            if (lip > 0f)
            {
                // Tuck the open rim into the upper-lip skin. Leave enough depth for
                // the visible strands and for the mouth to move behind the rim.
                var frontMinimum = beardRim[index] ? -.0012f : Mathf.Lerp(-.0004f, .0014f, outside);
                var frontMaximum = beardRim[index] ? .00015f : Mathf.Lerp(.0006f, .0022f, outside);
                var adjustment = Mathf.Clamp(Mathf.Clamp(gap, frontMinimum, frontMaximum) - gap, -.013f, .008f);
                amount = Mathf.Lerp(amount, adjustment, lip);
            }
            var offset = directions[index] * amount;
            if (chin > 0f) offset -= forward * Mathf.Max(0f, chin + Vector3.Dot(offset, forward));
            offsets[index] = inverse.MultiplyVector(offset);
        }
        cancellation.ThrowIfCancellationRequested();
        LimitSurfaceOffsets(points, triangles, groups, offsets, toSkin, restPoints,
            cancellation: cancellation, original: beforeInheritedFit);
        var repairedCards = beard ? FitUpperLipCards() : LiftHairCards();
        if (shapeHairEnds)
            repairedCards |= TaperLooseHairEnds(points, primary.Values, edges.Keys, offsets, directions, scalpSupport,
                gaps, inverse, cancellation);
        if (repairedCards)
            LimitSurfaceOffsets(points, triangles, groups, offsets, toSkin, restPoints,
                cancellation: cancellation, original: beforeInheritedFit);
        if (beard) FitChinAttachment();
        else
        {
            FitEarCards();
            var accepted = offsets.ToArray();
            if (AdjustGroomCards(points, triangles, groups, offsets, movable, toSkin, SideOutward, SideScalpClearance,
                    cancellation, (_, point, outward) => protectScalpCover
                        ? SideScalpSupportLimit(point, outward) : SideScalpClearance(point, outward),
                    sampleWideCards: protectScalpCover))
                LimitSurfaceOffsets(points, triangles, groups, offsets, toSkin, restPoints,
                    cancellation: cancellation, original: beforeInheritedFit, accepted: accepted);
            if (protectScalpCover) FitCoarseScalpCover();
        }
        cancellation.ThrowIfCancellationRequested();
        var rootUv = geometry.Uv != null
            ? SeatUpperLipTexture(geometry.Uv, triangles, points, groups, distance, anatomy, landmarks, cutout)
            : null;
        if (contactRig != null)
            geometry.Weights = FitBeardContactWeights(contactRig, surface, points, groups, primary.Values, offsets,
                directions, distance, toSkin, cancellation);
        if (geometry.BeforeBake == null && rootUv == null && geometry.Weights == null &&
            !offsets.Any(offset => offset.sqrMagnitude > 1e-10f)) return null;
        var moved = vertices.Select((point, index) => point + offsets[groups[index]]).ToArray();
        var before = BodyShapeNormals(vertices, triangles);
        var after = BodyShapeNormals(moved, triangles);
        for (var index = 0; index < normals.Length; index++)
        {
            if (movable != null && !movable[groups[index]]) continue;
            if (before[index] == Vector3.zero || after[index] == Vector3.zero) continue;
            var turn = Quaternion.FromToRotation(before[index], after[index]);
            normals[index] = turn * normals[index];
            if (tangents.Length != vertices.Length) continue;
            var tangent = turn * (Vector3)tangents[index];
            tangents[index] = new Vector4(tangent.x, tangent.y, tangent.z, tangents[index].w);
        }
        geometry.Vertices = moved;
        geometry.Uv = rootUv;
        return geometry;

        bool IsAttachment(int index) => directions[index] != Vector3.zero &&
            gaps[index] >= -.010f && gaps[index] <= (beard ? .018f : .014f);

        // Rear-facing card borders can be visible coverage rather than the root.
        bool SeatsScalpRim(int index) => scalpSupport[index] >= .35f &&
            (Mathf.Abs(gaps[index]) <= .003f || exterior[index] < .45f ||
             anatomy.MultiplyPoint3x4(points[index]).y > .75f);

        void SeatChinRim(int index)
        {
            var gap = gaps[index];
            var alignment = Vector3.Dot(skinNormals[index], forward);
            if (chinRegion[index] <= 0f || alignment < .42f) return;
            // The visible ends of the open chin seam need some overlap with the moving jaw.
            var overlap = Mathf.Lerp(.0007f, .0024f, exterior[index]);
            var inset = (gap + overlap) / alignment;
            if (gap >= .009f)
            {
                // An open edge can sit on the end of a free strand. Only close a wider
                // seam where the root still projects directly onto the jaw.
                if (!surface.Project(points[index], forward, out var frontGap, out _) ||
                    frontGap is < 0f or > .017f) return;
                inset = frontGap + overlap;
            }
            chinInset[index] = Mathf.Clamp(inset, 0f, gap < .009f ? .010f : .018f) * chinRegion[index];
        }

        void SpreadChinInset(int from, int to, float length)
        {
            var inset = Mathf.Max(0f, previousInset[from] - length * .25f) * chinRegion[to];
            chinInset[to] = Mathf.Max(chinInset[to], inset);
        }

        void FitChinAttachment()
        {
            if (movable != null || !primary.Values.Any(index => chinRegion[index] > .15f && gaps[index] > .0012f))
                return;
            var samples = new List<(Vector3 Normal, float Gap)>();
            Vector3[] accepted = null;
            foreach (var component in GroomSurfaceComponents(points.Length, primary.Values, edges.Keys))
            {
                cancellation.ThrowIfCancellationRequested();
                if (component.Length < 6 || component.Any(ReachesMouthOrCheek)) continue;
                SeatDetachedChin(component);
                var top = component.Max(index => anatomy.MultiplyPoint3x4(points[index]).y);
                foreach (var index in component)
                {
                    var height = anatomy.MultiplyPoint3x4(points[index]).y;
                    var rootWeight = ContactFade(top - .65f, top - .15f, height) * chinRegion[index];
                    if (rootWeight <= .05f || exterior[index] < .35f ||
                        !surface.Project(FittedPoint(index), Vector3.zero, out var gap, out var normal) ||
                        gap is <= .0012f or > .012f || Vector3.Dot(normal, up) > .2f) continue;

                    // Ease the visible root toward the chin while retaining the length of the tuft.
                    accepted ??= offsets.ToArray();
                    var travel = Mathf.Min(gap - .00065f, .0048f) * rootWeight;
                    offsets[index] -= inverse.MultiplyVector(normal * travel);
                }
            }
            if (accepted != null)
                LimitSurfaceOffsets(points, triangles, groups, offsets, toSkin, restPoints,
                    cancellation: cancellation, original: beforeInheritedFit, accepted: accepted);

            void SeatDetachedChin(int[] component)
            {
                samples.Clear();
                foreach (var vertex in component)
                {
                    if (!IsChinBacking(vertex) || !surface.Project(FittedPoint(vertex), skinNormals[vertex],
                            out var gap, out var normal) || gap > .014f) continue;
                    samples.Add((normal, gap));
                }
                if (samples.Count < 3) return;
                var closest = samples.Min(sample => sample.Gap);
                if (closest <= .0012f) return;

                // A disconnected tuft can translate with its backing without folding its root cards.
                var direction = Vector3.zero;
                foreach (var (normal, gap) in samples)
                    if (gap <= closest + .003f) direction -= normal;
                direction.Normalize();
                var travel = .006f;
                foreach (var (normal, gap) in samples)
                    LimitTravel(normal, gap - .00055f);
                foreach (var vertex in component)
                {
                    if (travel <= .0008f) break;
                    if (exterior[vertex] < .45f || !surface.Project(FittedPoint(vertex), Vector3.zero,
                            out var gap, out var normal)) continue;
                    LimitTravel(normal, gap + .0012f);
                }
                if (travel <= .0008f) return;
                var shift = inverse.MultiplyVector(direction * travel);
                foreach (var vertex in component)
                {
                    offsets[vertex] += shift;
                    if (accepted != null) accepted[vertex] = offsets[vertex];
                }

                void LimitTravel(Vector3 normal, float clearance)
                {
                    var approach = -Vector3.Dot(normal, direction);
                    if (approach > .15f) travel = Mathf.Min(travel, Mathf.Max(0f, clearance) / approach);
                }
            }

            Vector3 FittedPoint(int index) => points[index] + toSkin.MultiplyVector(offsets[index]);

            bool IsChinBacking(int index) => beardRim[index] && chinRegion[index] >= .28f &&
                exterior[index] < .45f && Vector3.Dot(skinNormals[index], up) < -.35f;

            bool ReachesMouthOrCheek(int index)
            {
                var point = anatomy.MultiplyPoint3x4(points[index]);
                return point.y > landmarks.y - .28f || Mathf.Abs(point.x) > landmarks.w * 1.65f;
            }
        }

        bool FitUpperLipCards()
        {
            var lifted = AdjustGroomCards(points, triangles, groups, offsets, movable, toSkin, _ => forward,
                (point, direction) => UpperLipCardClearance(point, surface, anatomy, landmarks, direction), cancellation);
            var seated = AdjustGroomCards(points, triangles, groups, offsets, movable, toSkin, _ => -forward,
                (point, _) => UpperLipInset(point), cancellation,
                limit: (_, point, _) => UpperLipInset(point), towardInterior: true);
            return lifted || seated;

            float UpperLipInset(Vector3 point)
            {
                var lip = UpperLipContact(anatomy.MultiplyPoint3x4(point), landmarks);
                if (lip <= .25f || !surface.ProjectOutermost(point, forward, .016f, out var depth)) return 0f;
                return Mathf.Clamp(depth - .0032f, 0f, .006f) * ContactFade(.25f, .85f, lip);
            }
        }

        bool LiftHairCards()
        {
            var sideLift = AdjustGroomCards(points, triangles, groups, offsets, movable, toSkin, SideOutward,
                (point, direction) => ExcludeEar(point,
                    SideburnCardClearance(point, surface, anatomy.MultiplyPoint3x4(point), direction)),
                cancellation, ScalpLiftLimit);
            var scalpLift = AdjustGroomCards(points, triangles, groups, offsets, movable, toSkin, ScalpOutward,
                (point, direction) => ExcludeEar(point,
                    ScalpCardClearance(point, surface, anatomy.MultiplyPoint3x4(point), direction)),
                cancellation, ScalpLiftLimit, sampleWideCards: true);
            return sideLift || scalpLift;

            float ExcludeEar(Vector3 point, float lift)
            {
                var local = anatomy.MultiplyPoint3x4(point);
                if (lift <= 0f || !InPinnaRegion(local)) return lift;
                var outward = SideOutward(point);
                return surface.ProjectOutermost(point, outward, .018f, out var gap) && gap is >= -.008f and <= .012f &&
                       OnPinna(point - outward * gap, outward) ? 0f : lift;
            }

            float ScalpLiftLimit(int index, Vector3 point, Vector3 outward)
            {
                // Correct the coverage of the card while keeping its open root seated.
                if (scalpRim[index]) return 0f;

                const float maximumLift = .0065f;
                var local = anatomy.MultiplyPoint3x4(point);
                var scalp = ScalpInfluence(local);
                if (scalp == 0f) return maximumLift;
                // A buried midpoint can need clearance while the same card's rim is already seated.
                var limit = surface.ProjectOutermost(point, outward, .017f, out var depth)
                    ? Mathf.Clamp(ScalpCoverClearance(local) + .0018f - depth, 0f, maximumLift)
                    : .0025f;
                return Mathf.Lerp(maximumLift, limit, scalp);
            }
        }

        void FitCoarseScalpCover()
        {
            // At lower detail, the scalp can cross a large hair triangle away from its vertices.
            // Hold the seated hairline and give the supported crown room to follow the posed head.
            var accepted = offsets.ToArray();
            var changed = false;
            foreach (var index in primary.Values)
            {
                if (scalpRim[index]) continue;
                var point = points[index] + toSkin.MultiplyVector(accepted[index]);
                var local = anatomy.MultiplyPoint3x4(point);
                var crown = ContactFade(.4f, 1.45f, local.y);
                if (crown == 0f) continue;
                var outward = ScalpOutward(point);
                if (!surface.ProjectOutermost(point, outward, .030f, out var depth)) continue;
                var support = ContactFade(.028f, .013f, Mathf.Abs(depth));
                var clearance = Mathf.Clamp(.009f - depth, 0f, .008f) * crown * support;
                if (clearance <= .00005f) continue;
                offsets[index] += inverse.MultiplyVector(outward * clearance);
                changed = true;
            }
            if (changed)
                LimitSurfaceOffsets(points, triangles, groups, offsets, toSkin, restPoints,
                    cancellation: cancellation, original: beforeInheritedFit, accepted: accepted);
        }

        float SideScalpClearance(Vector3 point, Vector3 outward)
        {
            var local = anatomy.MultiplyPoint3x4(point);
            var height = protectScalpCover ? ContactFade(-.15f, .16f, local.y) : ContactFade(.02f, .21f, local.y);
            var influence = height * ContactFade(1.45f, .95f, local.y) *
                            ContactFade(-1.95f, -2.52f, local.z) * ContactFade(-4.85f, -4.15f, local.z);
            if (influence <= .05f ||
                !surface.ProjectOutermost(point, outward, .016f, out var gap, out var normal) ||
                gap < (protectScalpCover ? -.0095f : -.006f) || gap >= .0047f ||
                Vector3.Dot(normal, outward) < (protectScalpCover ? .5f : .65f)) return 0f;

            // The pinna has a nearby back surface. The scalp above it needs clearance for the posed skin.
            if (SidePinnaBack(point, outward, gap, out _)) return 0f;
            return Mathf.Min(.0047f - gap, .006f) * influence;
        }

        float SideScalpSupportLimit(Vector3 point, Vector3 outward)
        {
            var local = anatomy.MultiplyPoint3x4(point);
            if (local.y is < -.45f or > 2.25f || local.z is < -4.7f or > -1.35f ||
                !surface.ProjectOutermost(point, outward, .022f, out var gap, out var normal) ||
                Vector3.Dot(normal, outward) < .5f) return 0f;

            // A wide card can cover the scalp between a clear corner and a corner tucked behind the ear.
            const float maximumLift = .0065f;
            if (SidePinnaBack(point, outward, gap, out var back))
                return Mathf.Clamp(-back - .0008f, 0f, maximumLift);
            return gap < -.0095f ? 0f : maximumLift;
        }

        bool SidePinnaBack(Vector3 point, Vector3 outward, float front, out float back) =>
            surface.ProjectBehind(point, outward, front, .022f, false, out back) && back - front <= .014f;

        void FitEarCards()
        {
            var fitted = points.Select((point, index) => point + toSkin.MultiplyVector(offsets[groups[index]])).ToArray();
            var local = fitted.Select(anatomy.MultiplyPoint3x4).ToArray();
            var visited = new HashSet<int>();

            for (var side = -1; side <= 1; side += 2)
            {
                var outward = across * side;
                bool OnEar(Vector3 point) => OnPinna(point, outward);
                Func<Vector3, bool> onEar = OnEar;
                var faces = new List<(int Index, float CrossingLength)>();
                var baselineLength = 0f;
                for (var index = 0; index < triangles.Length; index += 3)
                {
                    if (index % 768 == 0) cancellation.ThrowIfCancellationRequested();
                    var a = local[triangles[index]];
                    var b = local[triangles[index + 1]];
                    var c = local[triangles[index + 2]];
                    var min = Vector3.Min(a, Vector3.Min(b, c));
                    var max = Vector3.Max(a, Vector3.Max(b, c));
                    if ((side < 0 ? -min.x : max.x) < 1.65f || min.y > 1.75f || max.y < -1.45f ||
                        min.z > -1.55f || max.z < -4.55f) continue;
                    var length = Measure(index, fitted);
                    faces.Add((index, length));
                    baselineLength += length;
                }
                if (baselineLength < .003f) continue;

                workspace.PrepareEarFit(points.Length);
                var crossing = faces.Where(face => face.CrossingLength > 0f).Select(face => face.Index).ToArray();
                var support = workspace.Support;
                for (var index = 0; index < points.Length; index++) support[index] = float.PositiveInfinity;
                foreach (var face in crossing)
                    for (var corner = 0; corner < 3; corner++) support[groups[triangles[face + corner]]] = 0f;
                var neighbourhood = new List<(int First, int Last, float Length)>();
                foreach (var (first, last) in edges.Keys)
                {
                    if (Mathf.Min(local[first].x * side, local[last].x * side) < 1.65f) continue;
                    neighbourhood.Add((first, last, Vector3.Distance(fitted[first], fitted[last])));
                }

                // Keep the boundary of the moving patch connected to the remaining groom.
                const float supportReach = .021f;
                var previous = workspace.Previous;
                for (var pass = 0; pass < 9; pass++)
                {
                    Array.Copy(support, previous, points.Length);
                    foreach (var (first, last, length) in neighbourhood)
                    {
                        support[first] = Mathf.Min(support[first], previous[last] + length);
                        support[last] = Mathf.Min(support[last], previous[first] + length);
                    }
                }
                for (var index = 0; index < points.Length; index++)
                    support[index] = movable != null && !movable[index] ? 0f :
                        Mathf.Max(0f, 1f - support[index] / supportReach);
                var active = primary.Values.Where(CanMove).ToArray();
                if (active.Length == 0) continue;
                var connected = neighbourhood.Where(edge => CanMove(edge.First) || CanMove(edge.Last))
                    .Select(edge => (edge.First, edge.Last, Weight: 1f / Mathf.Max(edge.Length, .00125f))).ToArray();
                var weightSum = workspace.EdgeWeights;
                Array.Clear(weightSum, 0, points.Length);
                foreach (var (first, last, strength) in connected)
                {
                    weightSum[first] += strength;
                    weightSum[last] += strength;
                }

                var affected = faces.Where(face => CanMove(groups[triangles[face.Index]]) ||
                                                   CanMove(groups[triangles[face.Index + 1]]) ||
                                                   CanMove(groups[triangles[face.Index + 2]])).ToArray();
                var constraints = new List<(Vector3Int Vertices, Vector3 Weights, float Front, float Back, float Gain)>();
                var projections = workspace.Projections;
                foreach (var face in crossing)
                {
                    var a = triangles[face];
                    var b = triangles[face + 1];
                    var c = triangles[face + 2];
                    var ids = new Vector3Int(groups[a], groups[b], groups[c]);
                    var first = fitted[a];
                    var second = fitted[b];
                    var third = fitted[c];
                    var longest = Mathf.Max((second - first).sqrMagnitude,
                        Mathf.Max((third - first).sqrMagnitude, (third - second).sqrMagnitude));
                    // Sample wide cards more finely where a crossing can fall between their vertices.
                    var divisions = longest > .008f * .008f ? 4 : 2;
                    var step = 1f / divisions;
                    for (var i = 0; i <= divisions; i++)
                    for (var j = 0; j <= divisions - i; j++)
                    {
                        var weights = new Vector3(i * step, j * step, (divisions - i - j) * step);
                        var point = weights.x * first + weights.y * second + weights.z * third;
                        if (!CanMove(ids.x)) weights.x = 0f;
                        if (!CanMove(ids.y)) weights.y = 0f;
                        if (!CanMove(ids.z)) weights.z = 0f;
                        var gain = weights.sqrMagnitude;
                        if (gain <= 1e-8f) continue;
                        if (!projections.TryGetValue(point, out var request))
                        {
                            request = EarClearance(point);
                            projections.Add(point, request);
                        }
                        if (request.Front > .00005f || request.Back > .00005f)
                            constraints.Add((ids, weights, request.Front, request.Back, .6f / gain));
                    }
                }
                if (constraints.Count == 0) continue;

                var accepted = false;
                var trial = workspace.FirstOffsets;
                var preferred = workspace.SecondOffsets;
                var bestLength = affected.Sum(face => face.CrossingLength);
                TryFit(false, .009f);
                TryFit(true, .012f);
                if (!accepted) continue;
                Array.Copy(preferred, offsets, offsets.Length);
                for (var index = 0; index < points.Length; index++)
                    fitted[index] = points[index] + toSkin.MultiplyVector(offsets[groups[index]]);

                float Measure(int face, Vector3[] vertices) => surface.MeasureCrossings(vertices[triangles[face]],
                    vertices[triangles[face + 1]], vertices[triangles[face + 2]], visited, onEar);

                (float Front, float Back) EarClearance(Vector3 point)
                {
                    if (!InPinnaRegion(anatomy.MultiplyPoint3x4(point)) ||
                        !surface.ProjectOutermost(point, outward, .019f, out var depth) ||
                        Mathf.Abs(depth) > .015f) return default;
                    var inset = depth + .00065f;
                    if (surface.ProjectBehind(point, outward, depth, .022f, false, out var back) &&
                        (!surface.ProjectBehind(point, outward, back, .024f, true, out var scalp) ||
                         scalp - back >= .0015f)) inset = back + .0005f;
                    return (.00075f - depth, inset);
                }

                float ScalpCoverLimit(Vector3 point, float limit)
                {
                    // A card already behind the outer skin cannot uncover the visible scalp.
                    if (!surface.ProjectOutermost(point, outward, .024f, out var scalp) || scalp < .001f) return limit;
                    var anchor = point - outward * scalp;
                    var local = anatomy.MultiplyPoint3x4(anchor);
                    if (ScalpInfluence(local) < .35f) return limit;
                    // The ear itself covers the scalp along this direction. A card can pass behind it.
                    return InPinnaRegion(local) && (PinnaProminence(anchor, outward, local.z) >= .006f ||
                        surface.ProjectBehind(point, outward, scalp, .022f, false, out _))
                        ? limit : Mathf.Min(scalp - .00065f, limit);
                }

                void TryFit(bool behind, float limit)
                {
                    var requests = constraints.Where(row => (behind ? row.Back : row.Front) > .00005f)
                        .Select(row => (row.Vertices, row.Weights, Minimum: Mathf.Min(behind ? row.Back : row.Front, limit), row.Gain))
                        .ToArray();
                    if (requests.Length == 0) return;
                    var shift = workspace.Shift;
                    var neighbours = workspace.Neighbours;
                    Array.Clear(shift, 0, points.Length);
                    var scalpLimits = behind && protectScalpCover ? ScalpCoverLimits(limit) : null;
                    for (var pass = 0; pass < 24; pass++)
                    {
                        if (pass % 4 == 0) cancellation.ThrowIfCancellationRequested();
                        foreach (var index in active) previous[index] = shift[index];
                        foreach (var (ids, weights, minimum, gain) in requests)
                        {
                            var error = minimum - weights.x * shift[ids.x] - weights.y * shift[ids.y] -
                                        weights.z * shift[ids.z];
                            if (error <= 0f) continue;
                            shift[ids.x] += error * weights.x * gain;
                            shift[ids.y] += error * weights.y * gain;
                            shift[ids.z] += error * weights.z * gain;
                        }
                        foreach (var index in active) shift[index] = Mathf.Min(shift[index], limit * support[index]);
                        if (scalpLimits != null) ApplyScalpLimits(shift, scalpLimits);
                        Array.Clear(neighbours, 0, points.Length);
                        foreach (var (first, last, strength) in connected)
                        {
                            neighbours[first] += shift[last] * strength;
                            neighbours[last] += shift[first] * strength;
                        }
                        var change = 0f;
                        foreach (var index in active)
                        {
                            shift[index] = Mathf.Min(limit * support[index], .76f * shift[index] +
                                .24f * neighbours[index] / Mathf.Max(weightSum[index], 1e-8f));
                            change = Mathf.Max(change, Mathf.Abs(shift[index] - previous[index]));
                        }
                        if (pass >= 7 && change < .000015f) break;
                    }
                    if (scalpLimits != null) ApplyScalpLimits(shift, scalpLimits);

                    Array.Copy(offsets, trial, offsets.Length);
                    var direction = inverse.MultiplyVector(behind ? -outward : outward);
                    foreach (var index in active) trial[index] += direction * shift[index];
                    LimitSurfaceOffsets(points, triangles, groups, trial, toSkin, restPoints, cancellation: cancellation,
                        original: beforeInheritedFit, accepted: offsets);
                    var length = 0f;
                    foreach (var (face, _) in affected)
                    {
                        length += surface.MeasureCrossings(Moved(triangles[face]), Moved(triangles[face + 1]),
                            Moved(triangles[face + 2]), visited, onEar);
                        if (length >= bestLength - .001f) return;
                    }
                    bestLength = length;
                    (preferred, trial) = (trial, preferred);
                    accepted = true;

                    Vector3 Moved(int index) => points[index] + toSkin.MultiplyVector(trial[groups[index]]);
                }

                List<(Vector3Int Vertices, Vector3 Weights, float Limit)> ScalpCoverLimits(float shiftLimit)
                {
                    var limits = new List<(Vector3Int, Vector3, float)>();
                    for (var face = 0; face < triangles.Length; face += 3)
                    {
                        var a = triangles[face];
                        var b = triangles[face + 1];
                        var c = triangles[face + 2];
                        var first = groups[a];
                        var second = groups[b];
                        var third = groups[c];
                        if (first == second || first == third || second == third ||
                            !CanMove(first) && !CanMove(second) && !CanMove(third)) continue;
                        var ab = fitted[b] - fitted[a];
                        var ac = fitted[c] - fitted[a];
                        var longest = Mathf.Max(ab.sqrMagnitude, Mathf.Max(ac.sqrMagnitude, (ac - ab).sqrMagnitude));
                        if (longest <= .008f * .008f ||
                            Vector3.Dot(Vector3.Cross(ab, ac).normalized, outward) <= .2f) continue;
                        cancellation.ThrowIfCancellationRequested();

                        // The scalp can cut through a coarse triangle between clear corners.
                        var divisions = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(longest) / .004f), 3, 8);
                        var step = 1f / divisions;
                        for (var i = 0; i <= divisions; i++)
                        for (var j = 0; j <= divisions - i; j++)
                        {
                            var k = divisions - i - j;
                            if (i == divisions || j == divisions || k == divisions) continue;
                            var weights = new Vector3(i * step, j * step, k * step);
                            var inset = shiftLimit * (weights.x * support[first] + weights.y * support[second] +
                                                      weights.z * support[third]);
                            if (inset <= .00005f) continue;
                            var point = weights.x * fitted[a] + weights.y * fitted[b] + weights.z * fitted[c];
                            var permitted = ScalpCoverLimit(point, inset);
                            if (permitted >= inset) continue;
                            limits.Add((new Vector3Int(first, second, third), weights, permitted));
                        }
                    }
                    return limits;
                }

                static void ApplyScalpLimits(float[] shift,
                    List<(Vector3Int Vertices, Vector3 Weights, float Limit)> limits)
                {
                    foreach (var (vertices, weights, maximum) in limits)
                    {
                        var selected = new Vector3(shift[vertices.x], shift[vertices.y], shift[vertices.z]);
                        var inset = Vector3.Dot(selected, weights);
                        if (inset <= maximum) continue;
                        // Reduce the closest vertices first so a scalp limit cannot pull the whole cap off the ear.
                        selected = Vector3.Max(Vector3.zero, selected - (inset - maximum) / weights.sqrMagnitude * weights);
                        inset = Vector3.Dot(selected, weights);
                        if (inset > maximum) selected *= maximum / inset;
                        shift[vertices.x] = selected.x;
                        shift[vertices.y] = selected.y;
                        shift[vertices.z] = selected.z;
                    }
                }

                bool CanMove(int vertex) => support[vertex] > 0f;
            }
        }

        static bool InPinnaRegion(Vector3 point) => Mathf.Abs(point.x) is >= 2.05f and <= 5.8f &&
            point.y is >= -1.45f and <= 1.75f && point.z is >= -4.55f and <= -1.55f;

        bool OnPinna(Vector3 point, Vector3 outward)
        {
            var local = anatomy.MultiplyPoint3x4(point);
            return InPinnaRegion(local) && local.x * Vector3.Dot(across, outward) > 0f &&
                   PinnaProminence(point, outward, local.z) >= .002f;
        }

        float PinnaProminence(Vector3 point, Vector3 outward, float forwardPosition)
        {
            var temple = point + forward * ((-2.05f - forwardPosition) * faceScale);
            if (surface.ProjectOutermost(temple, outward, .024f, out var prominence)) return prominence;
            const float inward = .016f;
            return surface.ProjectOutermost(temple - outward * inward, outward, .024f, out prominence)
                ? prominence + inward : 0f;
        }

        Vector3 SideOutward(Vector3 point) => anatomy.MultiplyPoint3x4(point).x < 0f ? -across : across;

        Vector3 ScalpOutward(Vector3 point)
        {
            var local = anatomy.MultiplyPoint3x4(point);
            // The eye midpoint is in front of the scalp. Project outward from the skull,
            // including rearward across the bun and nape instead of projecting toward the crown.
            return (across * local.x + up * (local.y - .75f) +
                    forward * (local.z + 2.3f)).normalized;
        }
    }

    private static bool TaperLooseHairEnds(Vector3[] points, IEnumerable<int> vertices,
        IEnumerable<(int First, int Last)> edges, Vector3[] offsets, Vector3[] directions,
        float[] scalp, float[] gaps, Matrix4x4 fromSkin, CancellationToken cancellation)
    {
        var components = GroomSurfaceComponents(points.Length, vertices, edges)
            .OrderByDescending(group => group.Length).ToArray();
        if (components.Length < 5 || components[0].Length < 64 || components[0].Count(SeatsOnScalp) < 4) return false;

        var moved = false;
        foreach (var strand in components.Skip(1))
        {
            cancellation.ThrowIfCancellationRequested();
            if (strand.Length < 8 || strand.Length * 3 > components[0].Length) continue;
            var seated = strand.Where(SeatsOnScalp).ToArray();
            if (seated.Length < 2 || seated.Length * 2 >= strand.Length) continue;
            var root = Center(seated);
            var tip = strand.OrderByDescending(vertex => (points[vertex] - root).sqrMagnitude).First();
            var axis = (points[tip] - root).normalized;
            var length = Vector3.Dot(points[tip] - root, axis);
            if (length is < .019f or > .115f) continue;
            var terminal = strand.Where(vertex => Vector3.Dot(points[vertex] - root, axis) > length * .73f).ToArray();
            if (terminal.Length < 2) continue;

            // The centre between the terminal vertices keeps the natural bend
            // of the lock as the cross-section narrows.
            var head = Center(terminal);
            axis = (head - root).normalized;
            Vector3 Across(Vector3 point)
            {
                var relative = point - root;
                return relative - axis * Vector3.Dot(relative, axis);
            }
            var width = terminal.Max(vertex => Across(points[vertex]).magnitude);
            if (width < .0013f || width > length * .32f) continue;
            length = strand.Max(vertex => Vector3.Dot(points[vertex] - root, axis));
            foreach (var vertex in strand)
            {
                if (directions[vertex] != Vector3.zero && gaps[vertex] < .010f) continue;
                var point = points[vertex];
                var taper = ContactFade(.58f, .98f, Vector3.Dot(point - root, axis) / length);
                if (taper == 0f) continue;
                var across = Across(point);
                var round = Mathf.Clamp01(across.magnitude / width);
                var displacement = (-.62f * across - Mathf.Min(.0034f, length * .06f) * round * axis) * taper;
                offsets[vertex] += fromSkin.MultiplyVector(Vector3.ClampMagnitude(displacement, .0055f));
                moved = true;
            }
        }
        return moved;

        bool SeatsOnScalp(int vertex) => scalp[vertex] > .15f && Mathf.Abs(gaps[vertex]) <= .012f;

        Vector3 Center(IReadOnlyCollection<int> indices)
        {
            var sum = Vector3.zero;
            foreach (var index in indices) sum += points[index];
            return sum / indices.Count;
        }
    }

    private static IEnumerable<int[]> GroomSurfaceComponents(int vertexCount, IEnumerable<int> vertices,
        IEnumerable<(int First, int Last)> edges)
    {
        var parents = Enumerable.Range(0, vertexCount).ToArray();
        foreach (var (first, last) in edges) parents[Root(first)] = Root(last);
        return vertices.GroupBy(Root).Select(group => group.ToArray());

        int Root(int vertex)
        {
            while (parents[vertex] != vertex)
            {
                parents[vertex] = parents[parents[vertex]];
                vertex = parents[vertex];
            }
            return vertex;
        }
    }

    private static BoneWeight[] FitBeardContactWeights(BeardContactRig rig, ContactSurface surface,
        Vector3[] points, int[] groups, IEnumerable<int> roots, Vector3[] offsets, Vector3[] directions,
        float[] distance, Matrix4x4 toSkin, CancellationToken cancellation)
    {
        var fitted = new Dictionary<int, BoneWeight>();
        var influences = new Dictionary<int, float>();
        foreach (var root in roots)
        {
            if ((root & 255) == 0) cancellation.ThrowIfCancellationRequested();
            var attachment = ContactFade(.014f, .003f, distance[root]);
            if (attachment == 0f) continue;
            var point = points[root] + toSkin.MultiplyVector(offsets[root]);
            if (!surface.ProjectAnchor(point, directions[root], out var depth, out var anchor)) continue;
            var follow = attachment * ContactFade(.010f, .003f, Mathf.Abs(depth));
            if (follow < .05f) continue;

            influences.Clear();
            Add(rig.Skin[anchor.Vertices.x], anchor.Barycentric.x * follow, rig.Palette);
            Add(rig.Skin[anchor.Vertices.y], anchor.Barycentric.y * follow, rig.Palette);
            Add(rig.Skin[anchor.Vertices.z], anchor.Barycentric.z * follow, rig.Palette);
            if (influences.Values.Sum() < follow * .98f) continue;
            var native = rig.Beard[root];
            Add(native, 1f - follow, null);
            var best = influences.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key).Take(4).ToArray();
            var total = best.Sum(entry => entry.Value);
            var result = new BoneWeight
            {
                boneIndex0 = best[0].Key, weight0 = best[0].Value / total,
                boneIndex1 = best.Length > 1 ? best[1].Key : 0, weight1 = best.Length > 1 ? best[1].Value / total : 0f,
                boneIndex2 = best.Length > 2 ? best[2].Key : 0, weight2 = best.Length > 2 ? best[2].Value / total : 0f,
                boneIndex3 = best.Length > 3 ? best[3].Key : 0, weight3 = best.Length > 3 ? best[3].Value / total : 0f
            };
            if (!result.Equals(native)) fitted.Add(root, result);
        }
        if (fitted.Count == 0) return null;
        var weights = rig.Beard.ToArray();
        for (var index = 0; index < weights.Length; index++)
            if (fitted.TryGetValue(groups[index], out var weight)) weights[index] = weight;
        return weights;

        void Add(BoneWeight weights, float contribution, int[] palette)
        {
            for (var slot = 0; slot < 4; slot++)
            {
                var weight = BodyShapeWeight(weights, slot) * contribution;
                if (weight <= 0f) continue;
                var index = BodyShapeWeightIndex(weights, slot);
                if (palette != null) index = palette[index];
                if (index < 0) continue;
                influences.TryGetValue(index, out var previous);
                influences[index] = previous + weight;
            }
        }
    }

    private static Mesh ApplyGroomContact(Mesh source, GroomContactGeometry geometry)
    {
        if (geometry == null) return null;
        var target = CopyReadableSkin(source);
        try
        {
            target.vertices = geometry.Vertices;
            if (geometry.Weights != null) target.boneWeights = geometry.Weights;
            target.normals = geometry.Normals;
            if (geometry.Tangents.Length == geometry.Vertices.Length) target.tangents = geometry.Tangents;
            if (geometry.Uv != null) SetGroomRootUv(target, geometry.Uv, geometry.UvDimension);
            var bounds = source.bounds;
            foreach (var point in geometry.Vertices) bounds.Encapsulate(point);
            target.bounds = bounds;
            return target;
        }
        catch
        {
            UnityEngine.Object.Destroy(target);
            throw;
        }
    }

    private static float UpperLipCardClearance(Vector3 point, ContactSurface surface, Matrix4x4 anatomy,
        Vector4 landmarks, Vector3 outward)
    {
        var lip = UpperLipContact(anatomy.MultiplyPoint3x4(point), landmarks);
        if (lip <= .2f || !surface.ProjectOutermost(point, outward, .010f, out var depth) || depth >= -.0002f)
            return 0f;
        return Mathf.Min(.006f, .0008f - depth) * ContactFade(.2f, .75f, lip);
    }

    private static float RearScalpInfluence(Vector3 local) =>
        ContactFade(-2.7f, -4.3f, local.z) * ContactFade(-2.5f, -1.55f, local.y);

    private static float ScalpInfluence(Vector3 local) =>
        Mathf.Max(ContactFade(.50f, 1.25f, local.y), RearScalpInfluence(local));

    private static float ScalpCoverClearance(Vector3 local) => Mathf.Lerp(.0022f, .0032f, RearScalpInfluence(local));

    private static float ScalpCardClearance(Vector3 point, ContactSurface surface, Vector3 local, Vector3 outward)
    {
        var scalp = ScalpInfluence(local);
        var clearance = ScalpCoverClearance(local) - .0007f;
        if (scalp == 0f || !surface.ProjectOutermost(point, outward, .016f, out var depth) || depth >= clearance)
            return 0f;
        return Mathf.Min(clearance - depth, .006f) * scalp;
    }

    private static float SideburnCardClearance(Vector3 point, ContactSurface surface, Vector3 local, Vector3 outward)
    {
        var side = Mathf.Abs(local.x);
        var atTemple = ContactFade(1.8f, 2.35f, side) * ContactFade(3.6f, 3.15f, side) *
                      ContactFade(-2.85f, -2.32f, local.z) * ContactFade(-1.18f, -1.58f, local.z) *
                      ContactFade(-.55f, -.95f, local.y) * ContactFade(-2.3f, -2.05f, local.y);
        if (atTemple <= .12f || !surface.ProjectOutermost(point, outward, .014f, out var depth) || depth >= .0085f ||
            depth < -.006f) return 0f;

        // A side lock needs room for the cheek to move below its midsection.
        return Mathf.Min(.0065f, .0085f - depth) * ContactFade(.12f, .78f, atTemple);
    }

    private static bool AdjustGroomCards(Vector3[] points, int[] triangles, int[] groups, Vector3[] offsets, bool[] movable,
        Matrix4x4 toSkin, Func<Vector3, Vector3> outwardAt, Func<Vector3, Vector3, float> clearance,
        CancellationToken cancellation, Func<int, Vector3, Vector3, float> limit = null, bool towardInterior = false,
        bool sampleWideCards = false)
    {
        var fitted = points.Select((point, index) => point + toSkin.MultiplyVector(offsets[groups[index]])).ToArray();
        var correction = new float[points.Length];
        for (var index = 0; index < triangles.Length; index += 3)
        {
            if (index % 768 == 0) cancellation.ThrowIfCancellationRequested();
            var a = triangles[index];
            var b = triangles[index + 1];
            var c = triangles[index + 2];
            var first = fitted[a];
            var second = fitted[b];
            var third = fitted[c];
            var center = (first + second + third) / 3f;
            var outward = outwardAt(center);
            var normal = Vector3.Cross(second - first, third - first).normalized;
            if (Vector3.Dot(normal, towardInterior ? -outward : outward) <= .2f) continue;

            // Between the vertices of a coarse card, the face can still cut through the visible strands.
            var lift = clearance(center, outward);
            lift = Mathf.Max(lift, clearance((first + second) * .5f, outward));
            lift = Mathf.Max(lift, clearance((second + third) * .5f, outward));
            lift = Mathf.Max(lift, clearance((third + first) * .5f, outward));
            if (sampleWideCards && Mathf.Max((second - first).sqrMagnitude,
                    Mathf.Max((third - second).sqrMagnitude, (first - third).sqrMagnitude)) > .024f * .024f)
            {
                lift = Mathf.Max(lift, clearance(first, outward));
                lift = Mathf.Max(lift, clearance(second, outward));
                lift = Mathf.Max(lift, clearance(third, outward));
                lift = Mathf.Max(lift, clearance(Vector3.LerpUnclamped(center, first, .55f), outward));
                lift = Mathf.Max(lift, clearance(Vector3.LerpUnclamped(center, second, .55f), outward));
                lift = Mathf.Max(lift, clearance(Vector3.LerpUnclamped(center, third, .55f), outward));
            }
            if (lift == 0f) continue;
            correction[groups[a]] = Mathf.Max(correction[groups[a]], lift);
            correction[groups[b]] = Mathf.Max(correction[groups[b]], lift);
            correction[groups[c]] = Mathf.Max(correction[groups[c]], lift);
        }

        var fromSkin = toSkin.inverse;
        var changed = false;
        for (var index = 0; index < correction.Length; index++)
        {
            if (correction[index] == 0f || movable != null && !movable[index]) continue;
            var outward = outwardAt(fitted[index]);
            var lift = limit == null ? correction[index] : Mathf.Min(correction[index], limit(index, fitted[index], outward));
            if (lift == 0f || outward == Vector3.zero) continue;
            offsets[index] += fromSkin.MultiplyVector(outward) * lift;
            changed = true;
        }
        return changed;
    }

    private static void LimitSurfaceOffsets(Vector3[] points, int[] triangles, int[] groups, Vector3[] offsets,
        Matrix4x4 toSkin, Vector3[] restPoints = null, bool preserveShape = true, CancellationToken cancellation = default,
        (Vector3[] Contact, Vector3[] RestPoints)? original = null, Vector3[] accepted = null)
    {
        var unsafeGroups = new HashSet<int>();
        for (var pass = 0;; pass++)
        {
            cancellation.ThrowIfCancellationRequested();
            unsafeGroups.Clear();
            for (var index = 0; index < triangles.Length; index += 3)
            {
                var a = triangles[index];
                var b = triangles[index + 1];
                var c = triangles[index + 2];
                var groupA = groups[a];
                var groupB = groups[b];
                var groupC = groups[c];
                var start = offsets[groupA];
                var firstDelta = offsets[groupB] - start;
                var secondDelta = offsets[groupC] - start;
                if (firstDelta.Equals(Vector3.zero) && secondDelta.Equals(Vector3.zero)) continue;
                var first = toSkin.MultiplyVector(firstDelta);
                var second = toSkin.MultiplyVector(secondDelta);
                if (first == Vector3.zero && second == Vector3.zero) continue;
                if (PreservesTriangle(points, a, b, c, first, second, original?.Contact) &&
                    (restPoints == null || PreservesTriangle(restPoints, a, b, c, first, second, original?.RestPoints))) continue;
                unsafeGroups.Add(groupA);
                unsafeGroups.Add(groupB);
                unsafeGroups.Add(groupC);
            }
            if (unsafeGroups.Count == 0) return;
            foreach (var group in unsafeGroups)
            {
                if (accepted == null)
                    offsets[group] = pass < 8 ? offsets[group] * .5f : Vector3.zero;
                else
                    offsets[group] = pass < 8 ? Vector3.LerpUnclamped(accepted[group], offsets[group], .5f) : accepted[group];
            }
        }

        bool PreservesTriangle(Vector3[] surface, int a, int b, int c, Vector3 first, Vector3 second, Vector3[] reference)
        {
            var u = surface[b] - surface[a];
            var v = surface[c] - surface[a];
            var fittedU = u + first;
            var fittedV = v + second;
            if (!PreservesShape(u, v, fittedU, fittedV)) return false;
            // A contact adjustment can amplify a safe inherited morph when both
            // contribute to the same edge. Check the combined result as well.
            return reference == null || PreservesShape(reference[b] - reference[a], reference[c] - reference[a],
                fittedU, fittedV);
        }

        bool PreservesShape(Vector3 u, Vector3 v, Vector3 fittedU, Vector3 fittedV)
        {
            var before = Vector3.Cross(u, v);
            var area = before.sqrMagnitude;
            if (area < 1e-18f) return true;
            var after = Vector3.Cross(fittedU, fittedV);
            var alignment = Vector3.Dot(before, after);
            if (alignment < area * .18f) return false;
            if (!preserveShape) return true;
            // Keep the thickness and orientation of the card in both the authored
            // skinning rest frame and the frame with the face's morph applied.
            var fittedArea = after.sqrMagnitude;
            return fittedArea >= area * .52f &&
                   alignment * alignment >= area * fittedArea * .50f &&
                   PreservesEdge(u, fittedU) && PreservesEdge(v, fittedV) &&
                   PreservesEdge(v - u, fittedV - fittedU);
        }

        static bool PreservesEdge(Vector3 original, Vector3 fitted)
        {
            var length = original.magnitude;
            var minimum = Mathf.Max(0f, length * .72f - .0003f);
            var maximum = length * 1.45f + .0008f;
            return fitted.sqrMagnitude >= minimum * minimum && fitted.sqrMagnitude <= maximum * maximum;
        }
    }
}
