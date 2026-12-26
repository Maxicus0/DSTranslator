using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace DSTranslator
{
    // Joined letters overlap slightly. On faded text the overlap is blended twice and shows as a
    // light streak, so both quads are cut at the point where one letter hands over to the next.
    static class FadedJoins
    {
        public class Shape { public uint Code; public float X, Y, Width, Height, BearingX; }
        public class Atlas { public float Width, Height; public readonly List<Shape> Shapes = new List<Shape>(); }

        public static readonly Dictionary<string, Atlas> Atlases = new Dictionary<string, Atlas>();

        static readonly HashSet<uint> joinsRight = new HashSet<uint>(), joinsLeft = new HashSet<uint>();
        static bool failed;

        static FadedJoins()
        {
            // Columns: letter, isolated, final, initial, medial.
            for (int i = 0; i < ArabicForms.Letters.GetLength(0); i++)
            {
                uint final = (uint)ArabicForms.Letters[i, 2], initial = (uint)ArabicForms.Letters[i, 3],
                    medial = (uint)ArabicForms.Letters[i, 4];
                if (final != 0) joinsRight.Add(final);
                if (medial != 0) { joinsRight.Add(medial); joinsLeft.Add(medial); }
                if (initial != 0) joinsLeft.Add(initial);
            }
            for (int i = 0; i < ArabicForms.LamAlef.GetLength(0); i++)
                joinsRight.Add((uint)ArabicForms.LamAlef[i, 2]);
        }

        struct Quad { public Shape Shape; public float Left, Right, Bottom, Top, Pen; }

        static Quad Read(Atlas atlas, Vector3[] points, Il2CppSystem.Collections.Generic.List<Vector4> uvs, int first)
        {
            var quad = new Quad
            {
                Left = points[first].x, Right = points[first + 2].x,
                Bottom = points[first].y, Top = points[first + 1].y
            };
            // Skip empty quads and slanted (italic) ones.
            if (quad.Right - quad.Left <= 0f || Mathf.Abs(points[first + 1].x - quad.Left) > 0.01f) return quad;
            Vector4 low = uvs[first], high = uvs[first + 2];
            float x = (low.x + high.x) / 2f * atlas.Width, y = (low.y + high.y) / 2f * atlas.Height;
            foreach (var shape in atlas.Shapes)
            {
                if (x < shape.X || x > shape.X + shape.Width || y < shape.Y || y > shape.Y + shape.Height) continue;
                float pixels = (high.x - low.x) * atlas.Width;
                if (pixels <= 0f) break;
                float scale = (quad.Right - quad.Left) / pixels;
                quad.Shape = shape;
                quad.Pen = quad.Left - (shape.BearingX - (pixels - shape.Width) / 2f) * scale;
                break;
            }
            return quad;
        }

        public static void Trim(TMP_SubMeshUI sub, Action<object> log)
        {
            if (failed) return;
            try
            {
                var mesh = sub.mesh;
                if (mesh == null || sub.fontAsset == null || !Atlases.TryGetValue(sub.fontAsset.name, out var atlas)) return;
                var vertices = mesh.vertices;
                var points = new Vector3[vertices.Length];
                for (int i = 0; i < points.Length; i++) points[i] = vertices[i];
                var uvs = new Il2CppSystem.Collections.Generic.List<Vector4>();
                mesh.GetUVs(0, uvs);
                if (uvs.Count < points.Length) return;
                // Every letter is measured before any is cut: a trimmed quad no longer
                // tells where its letter starts, which left gaps at the next joint.
                var quads = new Quad[points.Length / 4];
                for (int q = 0; q < quads.Length; q++) quads[q] = Read(atlas, points, uvs, q * 4);
                bool changed = false;
                for (int i = 0; i + 7 < points.Length; i += 4)
                {
                    int a = i, b = i + 4;
                    if (points[a].x > points[b].x) { a = i + 4; b = i; }
                    var left = quads[a / 4];
                    var right = quads[b / 4];
                    if (left.Shape == null || right.Shape == null) continue;
                    if (!joinsRight.Contains(left.Shape.Code) || !joinsLeft.Contains(right.Shape.Code)) continue;
                    if (left.Top <= right.Bottom || right.Top <= left.Bottom) continue; // different lines
                    float cut = right.Pen;
                    if (left.Right <= right.Left + 0.01f || cut <= left.Left || cut >= right.Right) continue;
                    if (left.Right > cut) { Move(points, uvs, a + 2, a + 1, cut); Move(points, uvs, a + 3, a, cut); }
                    if (right.Left < cut) { Move(points, uvs, b, Opposite(b), cut); Move(points, uvs, b + 1, Opposite(b + 1), cut); }
                    changed = true;
                }
                if (!changed) return;
                mesh.vertices = points;
                mesh.SetUVs(0, uvs);
                sub.canvasRenderer.SetMesh(mesh);
            }
            catch (Exception e)
            {
                failed = true;
                log("FadedJoins: " + e);
            }
        }

        // Corners: 0 bottom left, 1 top left, 2 top right, 3 bottom right.
        // Moves one corner to x along its edge and keeps the picture in place.
        static int Opposite(int corner) => corner - corner % 4 + 3 - corner % 4;

        static void Move(Vector3[] points, Il2CppSystem.Collections.Generic.List<Vector4> uvs, int corner, int other, float x)
        {
            float part = (x - points[other].x) / (points[corner].x - points[other].x);
            var uv = uvs[corner];
            uv.x = uvs[other].x + (uv.x - uvs[other].x) * part;
            uvs[corner] = uv;
            points[corner].x = x;
        }
    }
}
