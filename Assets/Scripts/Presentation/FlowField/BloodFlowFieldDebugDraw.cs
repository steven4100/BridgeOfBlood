using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Playfield-space overlays for channel centerlines, influence ribbons, flow arrows, and false-color field.
/// </summary>
public sealed class BloodFlowFieldDebugDraw : IDisposable
{
    static readonly Color InfluenceColor = new Color(0.75f, 0.08f, 0.12f, 0.28f);
    static readonly Color ChannelWidthColor = new Color(1f, 0.45f, 0.2f, 0.45f);
    static readonly Color CenterlineColor = new Color(1f, 0.85f, 0.35f, 1f);
    static readonly Color TickColor = new Color(1f, 0.55f, 0.15f, 1f);
    static readonly Color ArrowColor = new Color(0.35f, 0.9f, 1f, 1f);

    readonly Mesh _overlayMesh = new Mesh { name = "BloodFlowFieldOverlay" };
    readonly Mesh _influenceMesh = new Mesh { name = "BloodFlowFieldInfluence" };
    readonly Mesh _lineMesh = new Mesh { name = "BloodFlowFieldLines" };
    readonly Material _overlayMaterial;
    readonly Material _influenceMaterial;
    readonly Material _lineMaterial;
    readonly List<Vector3> _verts = new List<Vector3>(256);
    readonly List<Vector2> _uvs = new List<Vector2>(4);
    readonly List<Color> _colors = new List<Color>(256);
    readonly List<int> _indices = new List<int>(256);

    public BloodFlowFieldDebugDraw()
    {
        _overlayMesh.hideFlags = HideFlags.HideAndDontSave;
        _influenceMesh.hideFlags = HideFlags.HideAndDontSave;
        _lineMesh.hideFlags = HideFlags.HideAndDontSave;
        _overlayMesh.MarkDynamic();
        _influenceMesh.MarkDynamic();
        _lineMesh.MarkDynamic();
        _overlayMaterial = new Material(Shader.Find("BridgeOfBlood/BloodFlowFieldDebug"))
        {
            name = "BloodFlowFieldOverlay",
            hideFlags = HideFlags.HideAndDontSave
        };
        _overlayMaterial.renderQueue = 3050;
        _influenceMaterial = new Material(Shader.Find("BridgeOfBlood/BloodFlowFieldDebugLines"))
        {
            name = "BloodFlowFieldInfluence",
            hideFlags = HideFlags.HideAndDontSave
        };
        _influenceMaterial.renderQueue = 3040;
        _influenceMaterial.SetColor("_Color", Color.white);
        _lineMaterial = new Material(Shader.Find("BridgeOfBlood/BloodFlowFieldDebugLines"))
        {
            name = "BloodFlowFieldLines",
            hideFlags = HideFlags.HideAndDontSave
        };
        _lineMaterial.renderQueue = 3060;
        _lineMaterial.SetColor("_Color", Color.white);
    }

    public void Draw(
        BloodFlowField field,
        Rect playfield,
        float influenceRadius,
        float channelWidth,
        float overlayOpacity,
        Vector2Int vectorGrid,
        float vectorScale,
        bool drawFalseColor,
        bool drawInfluence,
        bool drawCenterlines,
        bool drawVectors,
        Matrix4x4 localToWorld,
        Camera camera)
    {
        if (drawFalseColor && field.Texture != null)
            DrawOverlay(field, playfield, overlayOpacity, localToWorld, camera);

        if (drawInfluence || channelWidth > 0f)
        {
            RebuildInfluence(field.Channels, drawInfluence ? influenceRadius : 0f, channelWidth);
            if (_influenceMesh.vertexCount > 0)
                Graphics.DrawMesh(_influenceMesh, localToWorld, _influenceMaterial, 0, camera);
        }

        if (drawCenterlines || drawVectors)
        {
            RebuildLines(field, playfield, vectorGrid, vectorScale, drawCenterlines, drawVectors);
            if (_lineMesh.vertexCount > 0)
                Graphics.DrawMesh(_lineMesh, localToWorld, _lineMaterial, 0, camera);
        }
    }

    public void Dispose()
    {
        UnityEngine.Object.Destroy(_overlayMesh);
        UnityEngine.Object.Destroy(_influenceMesh);
        UnityEngine.Object.Destroy(_lineMesh);
        UnityEngine.Object.Destroy(_overlayMaterial);
        UnityEngine.Object.Destroy(_influenceMaterial);
        UnityEngine.Object.Destroy(_lineMaterial);
    }

    void DrawOverlay(BloodFlowField field, Rect playfield, float overlayOpacity, Matrix4x4 localToWorld, Camera camera)
    {
        RebuildOverlay(playfield);
        _overlayMaterial.SetTexture("_FlowField", field.Texture);
        _overlayMaterial.SetFloat("_MaxMagnitude", math.max(field.Evaluator.MaxMagnitude, 1e-5f));
        _overlayMaterial.SetFloat("_Opacity", overlayOpacity);
        Graphics.DrawMesh(_overlayMesh, localToWorld, _overlayMaterial, 0, camera);
    }

    void RebuildOverlay(Rect playfield)
    {
        _verts.Clear();
        _uvs.Clear();
        _indices.Clear();
        _verts.Add(new Vector3(playfield.xMin, playfield.yMin, 0f));
        _verts.Add(new Vector3(playfield.xMax, playfield.yMin, 0f));
        _verts.Add(new Vector3(playfield.xMin, playfield.yMax, 0f));
        _verts.Add(new Vector3(playfield.xMax, playfield.yMax, 0f));
        _uvs.Add(new Vector2(0f, 0f));
        _uvs.Add(new Vector2(1f, 0f));
        _uvs.Add(new Vector2(0f, 1f));
        _uvs.Add(new Vector2(1f, 1f));
        _indices.Add(0);
        _indices.Add(2);
        _indices.Add(1);
        _indices.Add(2);
        _indices.Add(3);
        _indices.Add(1);
        _overlayMesh.Clear();
        _overlayMesh.SetVertices(_verts);
        _overlayMesh.SetUVs(0, _uvs);
        _overlayMesh.SetTriangles(_indices, 0, false);
        _overlayMesh.RecalculateBounds();
    }

    void RebuildInfluence(ChannelSet channels, float radius, float channelWidth)
    {
        _verts.Clear();
        _colors.Clear();
        _indices.Clear();
        float halfWidth = math.max(0f, channelWidth) * 0.5f;
        if (radius <= 0f && halfWidth <= 0f)
        {
            _influenceMesh.Clear();
            return;
        }

        var points = channels.Points.AsArray();
        var ranges = channels.Ranges.AsArray();
        for (int c = 0; c < ranges.Length; c++)
        {
            int start = ranges[c].x;
            int count = ranges[c].y;
            int last = start + count - 1;
            for (int i = start; i < last; i++)
            {
                if (radius > 0f)
                    AddRibbon(points[i], points[i + 1], radius, InfluenceColor);
                if (halfWidth > 0f)
                    AddRibbon(points[i], points[i + 1], halfWidth, ChannelWidthColor);
            }
        }

        _influenceMesh.Clear();
        if (_verts.Count == 0)
            return;
        _influenceMesh.SetVertices(_verts);
        _influenceMesh.SetColors(_colors);
        _influenceMesh.SetTriangles(_indices, 0, false);
        _influenceMesh.RecalculateBounds();
    }

    void RebuildLines(
        BloodFlowField field,
        Rect playfield,
        Vector2Int vectorGrid,
        float vectorScale,
        bool drawCenterlines,
        bool drawVectors)
    {
        _verts.Clear();
        _colors.Clear();
        _indices.Clear();

        if (drawCenterlines)
        {
            var points = field.Channels.Points.AsArray();
            var tangents = field.Channels.Tangents.AsArray();
            var ranges = field.Channels.Ranges.AsArray();
            for (int c = 0; c < ranges.Length; c++)
            {
                int start = ranges[c].x;
                int count = ranges[c].y;
                int last = start + count - 1;
                for (int i = start; i < last; i++)
                    AddLine(points[i], points[i + 1], CenterlineColor);

                int tickStep = math.max(1, count / 8);
                for (int i = start; i < last; i += tickStep)
                {
                    float2 p = points[i];
                    float2 t = tangents[i];
                    AddLine(p, p + t * 18f, TickColor);
                }
            }
        }

        if (drawVectors)
        {
            int gx = math.max(1, vectorGrid.x);
            int gy = math.max(1, vectorGrid.y);
            float2 min = new float2(playfield.xMin, playfield.yMin);
            float2 size = new float2(playfield.width, playfield.height);
            for (int y = 0; y < gy; y++)
            {
                for (int x = 0; x < gx; x++)
                {
                    float2 uv = new float2((x + 0.5f) / gx, (y + 0.5f) / gy);
                    float2 p = min + size * uv;
                    float2 flow = field.Evaluator.SampleBilinear(p);
                    float mag = math.length(flow);
                    if (mag < 1e-3f)
                        continue;
                    AddArrow(p, flow * vectorScale, ArrowColor);
                }
            }
        }

        _lineMesh.Clear();
        if (_verts.Count == 0)
            return;
        _lineMesh.SetVertices(_verts);
        _lineMesh.SetColors(_colors);
        _lineMesh.SetTriangles(_indices, 0, false);
        _lineMesh.RecalculateBounds();
    }

    void AddRibbon(float2 a, float2 b, float radius, Color color)
    {
        float2 delta = b - a;
        float2 n = math.normalizesafe(new float2(-delta.y, delta.x), new float2(0f, 1f)) * radius;
        int i = _verts.Count;
        _verts.Add(new Vector3(a.x - n.x, a.y - n.y, 0f));
        _verts.Add(new Vector3(a.x + n.x, a.y + n.y, 0f));
        _verts.Add(new Vector3(b.x - n.x, b.y - n.y, 0f));
        _verts.Add(new Vector3(b.x + n.x, b.y + n.y, 0f));
        _colors.Add(color);
        _colors.Add(color);
        _colors.Add(color);
        _colors.Add(color);
        _indices.Add(i);
        _indices.Add(i + 2);
        _indices.Add(i + 1);
        _indices.Add(i + 1);
        _indices.Add(i + 2);
        _indices.Add(i + 3);
    }

    void AddLine(float2 a, float2 b, Color color)
    {
        AddRibbon(a, b, 3.5f, color);
    }

    void AddArrow(float2 origin, float2 delta, Color color)
    {
        float2 tip = origin + delta;
        AddLine(origin, tip, color);
        float mag = math.length(delta);
        if (mag < 1e-4f)
            return;
        float2 f = delta / mag;
        float2 r = new float2(-f.y, f.x);
        float head = mag * 0.28f;
        AddLine(tip, tip - f * head + r * head * 0.4f, color);
        AddLine(tip, tip - f * head - r * head * 0.4f, color);
    }
}
