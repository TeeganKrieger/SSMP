// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>A picture as points and triangles, so that any part of it can be drawn, also one cut from an atlas.</summary>
internal record HeadPicture(string Source, Texture Texture, Vector2[] Points, Vector2[] Uvs, int[] Triangles) {
    public Rect Bounds {
        get {
            var x = Points.Select(p => p.x).ToList();
            var y = Points.Select(p => p.y).ToList();
            return Rect.MinMaxRect(x.Min(), y.Min(), x.Max(), y.Max());
        }
    }
}

/// <summary>
/// A small mesh of the display. Its edges fade out over a short way, so that they stay smooth and unbroken at any size
/// of the screen.
/// </summary>
internal class IndicatorPatch {
    private readonly Mesh _mesh = new();
    private readonly List<float> _alphas = [];
    private Color _colour = Color.clear;

    public readonly GameObject Object;

    public IndicatorPatch(Transform parent, Material material, int layer, int order) {
        Object = new GameObject("Patch") { layer = parent.gameObject.layer };
        Object.transform.SetParent(parent, false);
        Object.AddComponent<MeshFilter>().sharedMesh = _mesh;
        var renderer = Object.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.sortingLayerID = layer;
        renderer.sortingOrder = order;
    }

    public void Destroy() => UnityEngine.Object.Destroy(_mesh);

    public void Paint(Color colour) {
        _colour = colour;
        _mesh.colors = _alphas.Select(a => new Color(colour.r, colour.g, colour.b, colour.a * a)).ToArray();
    }

    private void Set(List<Vector3> points, List<Vector2> uvs, List<float> alphas, List<int> triangles) {
        _mesh.Clear();
        _alphas.Clear();
        _alphas.AddRange(alphas);
        _mesh.SetVertices(points);
        _mesh.SetUVs(0, uvs);
        _mesh.SetTriangles(triangles, 0);
        Paint(_colour);
    }

    /// <summary>
    /// A part of a ring around the own origin, clockwise from the top. The profile goes across the ring: how far from
    /// the radius, and how strong there.
    /// </summary>
    public void Arc(float from, float sweep, float radius, params (float Out, float Alpha)[] profile) {
        var steps = System.Math.Max(2, Mathf.CeilToInt(sweep / 3f));
        var points = new List<Vector3>();
        var alphas = new List<float>();
        var triangles = new List<int>();
        for (var i = 0; i <= steps; i++) {
            var angle = (from + sweep * i / steps) * Mathf.Deg2Rad;
            var way = new Vector3(Mathf.Sin(angle), Mathf.Cos(angle), 0f);
            foreach (var (away, alpha) in profile) {
                points.Add(way * (radius + away));
                alphas.Add(alpha);
            }
        }

        var across = profile.Length;
        for (var i = 0; i < steps; i++) {
            for (var j = 0; j < across - 1; j++) {
                var a = i * across + j;
                triangles.AddRange([a, a + across, a + 1, a + 1, a + across, a + across + 1]);
            }
        }

        Set(points, points.Select(_ => new Vector2(0.5f, 0.5f)).ToList(), alphas, triangles);
    }

    /// <summary>A block around the own origin with a soft, round rim of the given width around it.</summary>
    public void SoftBlock(float width, float height, float rim) {
        const int corner = 5;
        var points = new List<Vector3> { Vector3.zero };
        var alphas = new List<float> { 1f };
        var triangles = new List<int>();
        for (var c = 0; c < 4; c++) {
            var x = c is 0 or 3 ? width / 2f : -width / 2f;
            var y = c < 2 ? height / 2f : -height / 2f;
            for (var i = 0; i <= corner; i++) {
                var angle = (c * 90f + 90f * i / corner) * Mathf.Deg2Rad;
                points.Add(new Vector3(x, y, 0f));
                alphas.Add(1f);
                points.Add(new Vector3(x + Mathf.Cos(angle) * rim, y + Mathf.Sin(angle) * rim, 0f));
                alphas.Add(0f);
            }
        }

        var pairs = (points.Count - 1) / 2;
        for (var i = 0; i < pairs; i++) {
            int inner = 1 + i * 2, next = 1 + (i + 1) % pairs * 2;
            triangles.AddRange([0, next, inner, inner, next, inner + 1, inner + 1, next, next + 1]);
        }

        Set(points, points.Select(_ => new Vector2(0.5f, 0.5f)).ToList(), alphas, triangles);
    }

    /// <summary>
    /// The lower part of a picture, from 0 (nothing) to 1 (all of it), with its middle at the own origin and its points
    /// made larger by the scale.
    /// </summary>
    public void Picture(HeadPicture picture, float scale, float part) {
        var bounds = picture.Bounds;
        var cut = bounds.yMin + bounds.height * Mathf.Clamp01(part);
        var points = new List<Vector3>();
        var uvs = new List<Vector2>();
        var triangles = new List<int>();
        var shape = new List<(Vector2 At, Vector2 Uv)>();
        for (var i = 0; part > 0f && i + 2 < picture.Triangles.Length; i += 3) {
            shape.Clear();
            for (var j = 0; j < 3; j++) {
                var a = picture.Triangles[i + j];
                var b = picture.Triangles[i + (j + 1) % 3];
                Vector2 from = picture.Points[a], to = picture.Points[b];
                if (from.y <= cut) shape.Add((from, picture.Uvs[a]));
                if (from.y <= cut == to.y <= cut) continue;

                var along = (cut - from.y) / (to.y - from.y);
                shape.Add((
                    Vector2.Lerp(from, to, along), Vector2.Lerp(picture.Uvs[a], picture.Uvs[b], along)
                ));
            }

            if (shape.Count < 3) continue;

            var first = points.Count;
            foreach (var (at, uv) in shape) {
                points.Add((at - bounds.center) * scale);
                uvs.Add(uv);
            }

            for (var j = 1; j < shape.Count - 1; j++) triangles.AddRange([first, first + j, first + j + 1]);
        }

        Set(points, uvs, points.Select(_ => 1f).ToList(), triangles);
    }
}
