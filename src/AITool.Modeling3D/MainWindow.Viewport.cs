using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using AITool.Modeling3D.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;

namespace AITool.Modeling3D;

public sealed partial class MainWindow
{
    // ---------- camera ----------

    private readonly record struct Camera(Vector3 Eye, Vector3 Forward, Vector3 Right,
        Vector3 Up, double Focal, double CenterX, double CenterY);

    private Camera GetCamera()
    {
        var yaw = _camYawDeg * Math.PI / 180.0;
        var pitch = Math.Clamp(_camPitchDeg, -89, 89) * Math.PI / 180.0;
        var offset = new Vector3(
            (float)(Math.Sin(yaw) * Math.Cos(pitch)),
            (float)Math.Sin(pitch),
            (float)(-Math.Cos(yaw) * Math.Cos(pitch))) * (float)_camDistance;
        var eye = _camTarget + offset;
        var forward = Vector3.Normalize(_camTarget - eye);
        var right = new Vector3((float)Math.Cos(yaw), 0, (float)Math.Sin(yaw));
        var up = Vector3.Cross(forward, right);
        var focal = _renderHeight * 0.5 / Math.Tan(22.5 * Math.PI / 180.0);
        return new Camera(eye, forward, right, up, focal,
            _renderWidth / 2.0, _renderHeight / 2.0);
    }

    private Vector3 ToView(Camera cam, Vector3 world)
    {
        var rel = world - cam.Eye;
        return new Vector3(
            Vector3.Dot(rel, cam.Right),
            Vector3.Dot(rel, cam.Up),
            Vector3.Dot(rel, cam.Forward));
    }

    private (double X, double Y, double Depth)? Project(Camera cam, Vector3 world)
    {
        var view = ToView(cam, world);
        if (view.Z <= 0.05f) return null;
        return (cam.CenterX + view.X / view.Z * cam.Focal,
            cam.CenterY - view.Y / view.Z * cam.Focal, view.Z);
    }

    private (Vector3 Origin, Vector3 Direction) ScreenRay(Camera cam, Point point)
    {
        var x = (point.X - cam.CenterX) / cam.Focal;
        var y = -(point.Y - cam.CenterY) / cam.Focal;
        var direction = Vector3.Normalize(
            cam.Right * (float)x + cam.Up * (float)y + cam.Forward);
        return (cam.Eye, direction);
    }

    private void FrameSelection()
    {
        var objects = SelectedObjects.Count > 0 ? SelectedObjects : _scene.Objects;
        FrameObjects(objects);
    }

    private void FrameAll() => FrameObjects(_scene.Objects.Where(o => o.Visible).ToList());

    private void FrameObjects(List<MeshObject> objects)
    {
        if (objects.Count == 0) return;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var obj in objects)
        {
            var (objMin, objMax) = obj.BoundsWorld();
            min = Vector3.Min(min, objMin);
            max = Vector3.Max(max, objMax);
        }
        _camTarget = (min + max) * 0.5f;
        var radius = Math.Max(0.5f, (max - min).Length() * 0.5f);
        _camDistance = Math.Clamp(radius / Math.Tan(22.5 * Math.PI / 180.0) * 1.25,
            0.5, 500);
        RenderViewport();
    }

    // ---------- rendering (software rasterizer into a WriteableBitmap) ----------

    private readonly record struct Rgb(double R, double G, double B)
    {
        public Rgb Scale(double factor) => new(R * factor, G * factor, B * factor);
        public Rgb Mix(Rgb other, double t) => new(
            R + (other.R - R) * t, G + (other.G - G) * t, B + (other.B - B) * t);
    }

    private void RenderViewport()
    {
        if (_viewportBorder == null) return;
        var actualWidth = _viewportBorder.ActualWidth;
        var actualHeight = _viewportBorder.ActualHeight;
        if (actualWidth < 16 || actualHeight < 16) return;

        var scale = Math.Min(1.0, Math.Min(1600 / actualWidth, 1000 / actualHeight));
        _renderWidth = Math.Max(16, (int)(actualWidth * scale));
        _renderHeight = Math.Max(16, (int)(actualHeight * scale));
        if (_bitmap == null || _bitmap.PixelWidth != _renderWidth ||
            _bitmap.PixelHeight != _renderHeight)
        {
            _bitmap = new WriteableBitmap(_renderWidth, _renderHeight);
            _viewportImage.Source = _bitmap;
            _pixels = new byte[_renderWidth * _renderHeight * 4];
            _depth = new float[_renderWidth * _renderHeight];
        }

        // Background: vertical gradient, Blender-viewport style.
        for (var y = 0; y < _renderHeight; y++)
        {
            var t = (double)y / _renderHeight;
            var shade = (byte)(72 - 26 * t);
            for (var x = 0; x < _renderWidth; x++)
            {
                var i = (y * _renderWidth + x) * 4;
                _pixels[i] = shade;
                _pixels[i + 1] = shade;
                _pixels[i + 2] = (byte)(shade + 4);
                _pixels[i + 3] = 255;
            }
        }
        Array.Fill(_depth, float.MaxValue);

        var cam = GetCamera();
        if (_showGrid) DrawGrid(cam);
        DrawMeshes(cam);
        DrawGizmo(cam);
        if (_boxSelecting)
        {
            DrawLineScreen(_boxStart.X, _boxStart.Y, _boxCurrent.X, _boxStart.Y,
                new Rgb(1, 1, 1));
            DrawLineScreen(_boxCurrent.X, _boxStart.Y, _boxCurrent.X, _boxCurrent.Y,
                new Rgb(1, 1, 1));
            DrawLineScreen(_boxCurrent.X, _boxCurrent.Y, _boxStart.X, _boxCurrent.Y,
                new Rgb(1, 1, 1));
            DrawLineScreen(_boxStart.X, _boxCurrent.Y, _boxStart.X, _boxStart.Y,
                new Rgb(1, 1, 1));
        }

        using (var stream = _bitmap.PixelBuffer.AsStream())
        {
            stream.Position = 0;
            stream.Write(_pixels, 0, _pixels.Length);
        }
        _bitmap.Invalidate();
    }

    private void DrawGrid(Camera cam)
    {
        const int extent = 10;
        var gridColor = new Rgb(0.32, 0.32, 0.34);
        for (var i = -extent; i <= extent; i++)
        {
            if (i != 0)
            {
                DrawWorldLine(cam, new Vector3(i, 0, -extent), new Vector3(i, 0, extent),
                    gridColor);
                DrawWorldLine(cam, new Vector3(-extent, 0, i), new Vector3(extent, 0, i),
                    gridColor);
            }
        }
        // Unity axis colors: X red, Z blue (Y green is drawn at the origin).
        DrawWorldLine(cam, new Vector3(-extent, 0, 0), new Vector3(extent, 0, 0),
            new Rgb(0.75, 0.25, 0.25));
        DrawWorldLine(cam, new Vector3(0, 0, -extent), new Vector3(0, 0, extent),
            new Rgb(0.25, 0.35, 0.85));
        DrawWorldLine(cam, Vector3.Zero, new Vector3(0, 1, 0), new Rgb(0.3, 0.8, 0.3));
    }

    private void DrawWorldLine(Camera cam, Vector3 a, Vector3 b, Rgb color,
        int thickness = 1, bool depthTest = false)
    {
        var viewA = ToView(cam, a);
        var viewB = ToView(cam, b);
        const float near = 0.05f;
        if (viewA.Z <= near && viewB.Z <= near) return;
        if (viewA.Z <= near || viewB.Z <= near)
        {
            var t = (near - viewA.Z) / (viewB.Z - viewA.Z);
            var clipped = Vector3.Lerp(viewA, viewB, t);
            if (viewA.Z <= near) viewA = clipped;
            else viewB = clipped;
        }
        var (ax, ay) = ViewToScreen(cam, viewA);
        var (bx, by) = ViewToScreen(cam, viewB);
        DrawLineScreen(ax, ay, bx, by, color, thickness,
            depthTest ? viewA.Z : null, depthTest ? viewB.Z : null);
    }

    private (double X, double Y) ViewToScreen(Camera cam, Vector3 view) =>
        (cam.CenterX + view.X / view.Z * cam.Focal,
            cam.CenterY - view.Y / view.Z * cam.Focal);

    private void DrawMeshes(Camera cam)
    {
        var lightDirection = Vector3.Normalize(new Vector3(-0.45f, 0.8f, -0.55f));
        foreach (var obj in _scene.Objects)
        {
            if (!obj.Visible || obj.Vertices.Count == 0) continue;
            var matrix = obj.WorldMatrix();
            var worldVertices = obj.Vertices
                .Select(v => Vector3.Transform(v, matrix)).ToArray();
            var viewVertices = worldVertices.Select(v => ToView(cam, v)).ToArray();
            var vertexNormals = obj.VertexNormalsLocal()
                .Select(n => obj.TransformDirection(n)).ToArray();
            var selected = _selectedObjects.Contains(obj.Id);
            var isActive = obj.Id == _activeObjectId;

            var baseColor = _shading switch
            {
                ShadingMode.Wireframe => new Rgb(0.18, 0.18, 0.19),
                ShadingMode.Solid => new Rgb(0.72, 0.72, 0.74),
                _ => new Rgb(obj.Material.R, obj.Material.G, obj.Material.B),
            };
            if (selected && _mode == ComponentMode.Object)
                baseColor = baseColor.Mix(new Rgb(1, 0.55, 0.1), 0.22);

            for (var faceIndex = 0; faceIndex < obj.Faces.Count; faceIndex++)
            {
                var face = obj.Faces[faceIndex];
                if (face.Length < 3) continue;
                var faceNormal = obj.TransformDirection(obj.FaceNormalLocal(faceIndex));
                var facing = Vector3.Dot(faceNormal,
                    Vector3.Normalize(cam.Eye - worldVertices[face[0]]));
                if (_backfaceCulling && facing <= 0) continue;

                for (var i = 1; i + 1 < face.Length; i++)
                {
                    var indices = new[] { face[0], face[i], face[i + 1] };
                    var polygon = indices.Select(index => new ViewVertex(
                        viewVertices[index],
                        obj.SmoothShading ? vertexNormals[index] : faceNormal)).ToList();
                    polygon = ClipNear(polygon);
                    for (var j = 1; j + 1 < polygon.Count; j++)
                    {
                        RasterizeTriangle(cam, polygon[0], polygon[j], polygon[j + 1],
                            baseColor, lightDirection, facing < 0);
                    }
                }

                if (isActive && _mode == ComponentMode.Face &&
                    _selectedFaces.Contains(faceIndex))
                {
                    for (var i = 1; i + 1 < face.Length; i++)
                    {
                        var indices = new[] { face[0], face[i], face[i + 1] };
                        var polygon = indices.Select(index => new ViewVertex(
                            viewVertices[index], faceNormal)).ToList();
                        polygon = ClipNear(polygon);
                        for (var j = 1; j + 1 < polygon.Count; j++)
                        {
                            RasterizeHighlight(cam, polygon[0], polygon[j],
                                polygon[j + 1], new Rgb(1, 0.55, 0.1));
                        }
                    }
                }
            }

            // Edges: always in wireframe, otherwise for selection/component modes.
            var drawEdges = _shading == ShadingMode.Wireframe || selected ||
                (isActive && _mode != ComponentMode.Object);
            if (drawEdges)
            {
                var edgeColor = _shading == ShadingMode.Wireframe
                    ? (selected ? new Rgb(1, 0.7, 0.3) : new Rgb(0.75, 0.75, 0.78))
                    : new Rgb(0.12, 0.12, 0.13);
                foreach (var (a, b) in obj.GetEdges())
                {
                    var isSelectedEdge = isActive && _mode == ComponentMode.Edge &&
                        _selectedEdges.Contains((a, b));
                    DrawWorldLine(cam, worldVertices[a], worldVertices[b],
                        isSelectedEdge ? new Rgb(1, 0.55, 0.1) : edgeColor,
                        isSelectedEdge ? 3 : 1, depthTest: true);
                }
            }

            // Component points for the active object.
            if (isActive && _mode == ComponentMode.Vertex)
            {
                for (var i = 0; i < worldVertices.Length; i++)
                {
                    if (Project(cam, worldVertices[i]) is not { } p) continue;
                    var color = _selectedVertices.Contains(i)
                        ? new Rgb(1, 0.55, 0.1)
                        : new Rgb(0.1, 0.1, 0.1);
                    FillSquare(p.X, p.Y, _selectedVertices.Contains(i) ? 4 : 3,
                        color, p.Depth);
                }
            }
            else if (isActive && _mode == ComponentMode.Face)
            {
                for (var i = 0; i < obj.Faces.Count; i++)
                {
                    var center = obj.TransformPoint(obj.FaceCenterLocal(i));
                    if (Project(cam, center) is not { } p) continue;
                    FillSquare(p.X, p.Y, 2,
                        _selectedFaces.Contains(i)
                            ? new Rgb(1, 0.55, 0.1)
                            : new Rgb(0.15, 0.15, 0.15), p.Depth);
                }
            }
        }
    }

    private readonly record struct ViewVertex(Vector3 View, Vector3 Normal);

    private static List<ViewVertex> ClipNear(List<ViewVertex> polygon)
    {
        const float near = 0.05f;
        var result = new List<ViewVertex>();
        for (var i = 0; i < polygon.Count; i++)
        {
            var current = polygon[i];
            var previous = polygon[(i - 1 + polygon.Count) % polygon.Count];
            var currentInside = current.View.Z >= near;
            var previousInside = previous.View.Z >= near;
            if (currentInside != previousInside)
            {
                var t = (near - previous.View.Z) / (current.View.Z - previous.View.Z);
                result.Add(new ViewVertex(
                    Vector3.Lerp(previous.View, current.View, t),
                    Vector3.Lerp(previous.Normal, current.Normal, t)));
            }
            if (currentInside) result.Add(current);
        }
        return result;
    }

    private void RasterizeTriangle(Camera cam, ViewVertex a, ViewVertex b, ViewVertex c,
        Rgb baseColor, Vector3 lightDirection, bool flipNormal)
    {
        var (ax, ay) = ViewToScreen(cam, a.View);
        var (bx, by) = ViewToScreen(cam, b.View);
        var (cx, cy) = ViewToScreen(cam, c.View);
        var area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        if (Math.Abs(area) < 1e-9) return;

        var minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
        var maxX = Math.Min(_renderWidth - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
        var minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
        var maxY = Math.Min(_renderHeight - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
        var invA = 1.0 / a.View.Z;
        var invB = 1.0 / b.View.Z;
        var invC = 1.0 / c.View.Z;

        for (var y = minY; y <= maxY; y++)
        for (var x = minX; x <= maxX; x++)
        {
            var px = x + 0.5;
            var py = y + 0.5;
            var w0 = ((bx - px) * (cy - py) - (by - py) * (cx - px)) / area;
            var w1 = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) / area;
            var w2 = 1 - w0 - w1;
            if (w0 < 0 || w1 < 0 || w2 < 0) continue;
            var invDepth = w0 * invA + w1 * invB + w2 * invC;
            if (invDepth <= 0) continue;
            var depth = (float)(1.0 / invDepth);
            var pixelIndex = y * _renderWidth + x;
            if (depth >= _depth[pixelIndex]) continue;

            var normal = a.Normal * (float)(w0 * invA / invDepth)
                + b.Normal * (float)(w1 * invB / invDepth)
                + c.Normal * (float)(w2 * invC / invDepth);
            if (normal.LengthSquared() > 1e-9f) normal = Vector3.Normalize(normal);
            if (flipNormal) normal = -normal;
            var diffuse = Math.Max(0f, Vector3.Dot(normal, lightDirection));
            var shade = _shading == ShadingMode.Wireframe
                ? 1.0
                : 0.32 + 0.68 * diffuse;
            _depth[pixelIndex] = depth;
            WritePixel(x, y, baseColor.Scale(shade));
        }
    }

    private void RasterizeHighlight(Camera cam, ViewVertex a, ViewVertex b, ViewVertex c,
        Rgb color)
    {
        var (ax, ay) = ViewToScreen(cam, a.View);
        var (bx, by) = ViewToScreen(cam, b.View);
        var (cx, cy) = ViewToScreen(cam, c.View);
        var area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        if (Math.Abs(area) < 1e-9) return;
        var minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
        var maxX = Math.Min(_renderWidth - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
        var minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
        var maxY = Math.Min(_renderHeight - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
        var depth = Math.Min(a.View.Z, Math.Min(b.View.Z, c.View.Z));
        for (var y = minY; y <= maxY; y++)
        for (var x = minX; x <= maxX; x++)
        {
            var px = x + 0.5;
            var py = y + 0.5;
            var w0 = ((bx - px) * (cy - py) - (by - py) * (cx - px)) / area;
            var w1 = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) / area;
            if (w0 < 0 || w1 < 0 || w0 + w1 > 1) continue;
            if (depth > _depth[y * _renderWidth + x] + 0.05f) continue;
            BlendPixel(x, y, color, 0.45);
        }
    }

    private void WritePixel(int x, int y, Rgb color)
    {
        var i = (y * _renderWidth + x) * 4;
        _pixels[i] = ToByte(color.B);
        _pixels[i + 1] = ToByte(color.G);
        _pixels[i + 2] = ToByte(color.R);
        _pixels[i + 3] = 255;
    }

    private void BlendPixel(int x, int y, Rgb color, double alpha)
    {
        var i = (y * _renderWidth + x) * 4;
        _pixels[i] = ToByte(color.B * alpha + _pixels[i] / 255.0 * (1 - alpha));
        _pixels[i + 1] = ToByte(color.G * alpha + _pixels[i + 1] / 255.0 * (1 - alpha));
        _pixels[i + 2] = ToByte(color.R * alpha + _pixels[i + 2] / 255.0 * (1 - alpha));
    }

    private static byte ToByte(double value) =>
        (byte)Math.Clamp(Math.Round(value * 255), 0, 255);

    private void DrawLineScreen(double x0, double y0, double x1, double y1, Rgb color,
        int thickness = 1, double? depth0 = null, double? depth1 = null)
    {
        var steps = (int)Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        if (steps == 0) steps = 1;
        if (steps > 20000) return;
        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            var x = (int)Math.Round(x0 + (x1 - x0) * t);
            var y = (int)Math.Round(y0 + (y1 - y0) * t);
            double? depth = depth0.HasValue && depth1.HasValue
                ? depth0.Value + (depth1.Value - depth0.Value) * t
                : null;
            for (var dy = 0; dy < thickness; dy++)
            for (var dx = 0; dx < thickness; dx++)
            {
                var px = x + dx - thickness / 2;
                var py = y + dy - thickness / 2;
                if (px < 0 || py < 0 || px >= _renderWidth || py >= _renderHeight)
                    continue;
                if (depth.HasValue &&
                    depth.Value > _depth[py * _renderWidth + px] + 0.03)
                    continue;
                WritePixel(px, py, color);
            }
        }
    }

    private void FillSquare(double centerX, double centerY, int radius, Rgb color,
        double depth)
    {
        for (var y = (int)centerY - radius; y <= (int)centerY + radius; y++)
        for (var x = (int)centerX - radius; x <= (int)centerX + radius; x++)
        {
            if (x < 0 || y < 0 || x >= _renderWidth || y >= _renderHeight) continue;
            if (depth > _depth[y * _renderWidth + x] + 0.05) continue;
            WritePixel(x, y, color);
        }
    }

    private Vector3 SelectionCenter()
    {
        if (_mode != ComponentMode.Object && ActiveObject is { } active)
        {
            var vertices = SelectedComponentVertices();
            if (vertices.Count > 0)
            {
                var sum = Vector3.Zero;
                foreach (var i in vertices) sum += active.Vertices[i];
                return active.TransformPoint(sum / vertices.Count);
            }
            return active.CenterWorld();
        }
        var objects = SelectedObjects;
        if (objects.Count == 0) return _camTarget;
        var center = Vector3.Zero;
        foreach (var obj in objects) center += obj.CenterWorld();
        return center / objects.Count;
    }

    private HashSet<int> SelectedComponentVertices()
    {
        var result = new HashSet<int>(_selectedVertices);
        foreach (var (a, b) in _selectedEdges)
        {
            result.Add(a);
            result.Add(b);
        }
        if (ActiveObject is { } active)
        {
            foreach (var faceIndex in _selectedFaces)
            {
                if (faceIndex < active.Faces.Count)
                    foreach (var i in active.Faces[faceIndex]) result.Add(i);
            }
        }
        return result;
    }

    private void DrawGizmo(Camera cam)
    {
        if (_tool == Tool.Select) return;
        if (_selectedObjects.Count == 0 && _mode == ComponentMode.Object) return;
        var center = SelectionCenter();
        var length = (float)(_camDistance * 0.16);
        var axes = new[]
        {
            (Axis.X, Vector3.UnitX, new Rgb(0.9, 0.25, 0.25)),
            (Axis.Y, Vector3.UnitY, new Rgb(0.3, 0.85, 0.3)),
            (Axis.Z, Vector3.UnitZ, new Rgb(0.3, 0.45, 0.95)),
        };
        foreach (var (axis, direction, color) in axes)
        {
            var dimmed = _axisConstraint != Axis.None && _axisConstraint != axis;
            var drawColor = dimmed ? color.Scale(0.35) : color;
            if (_tool == Tool.Rotate)
            {
                // Rotation ring in the plane perpendicular to the axis.
                var tangent = Math.Abs(direction.Y) > 0.9f
                    ? Vector3.UnitX
                    : Vector3.Normalize(Vector3.Cross(Vector3.UnitY, direction));
                var bitangent = Vector3.Cross(direction, tangent);
                var previous = center + tangent * length;
                for (var i = 1; i <= 48; i++)
                {
                    var angle = i / 48.0 * Math.PI * 2;
                    var point = center
                        + tangent * (float)(Math.Cos(angle) * length)
                        + bitangent * (float)(Math.Sin(angle) * length);
                    DrawWorldLine(cam, previous, point, drawColor, 2);
                    previous = point;
                }
            }
            else
            {
                var end = center + direction * length;
                DrawWorldLine(cam, center, end, drawColor, 2);
                if (Project(cam, end) is { } p)
                    FillSquare(p.X, p.Y, _tool == Tool.Scale ? 5 : 3, drawColor,
                        double.MinValue);
            }
        }
        if (Project(cam, center) is { } centerPoint)
            FillSquare(centerPoint.X, centerPoint.Y, 3, new Rgb(1, 1, 1),
                double.MinValue);
    }

    // ---------- picking ----------

    private (MeshObject Object, int Face, double Distance)? PickObject(Point point)
    {
        var cam = GetCamera();
        var (origin, direction) = ScreenRay(cam, point);
        (MeshObject, int, double)? best = null;
        foreach (var obj in _scene.Objects)
        {
            if (!obj.Visible) continue;
            if (PickMesh(obj, origin, direction) is { } hit &&
                (best == null || hit.Distance < best.Value.Item3))
            {
                best = (obj, hit.Face, hit.Distance);
            }
        }
        return best;
    }

    private (int Face, double Distance)? PickMesh(MeshObject obj, Vector3 origin,
        Vector3 direction)
    {
        var matrix = obj.WorldMatrix();
        if (!Matrix4x4.Invert(matrix, out var inverse)) return null;
        var localOrigin = Vector3.Transform(origin, inverse);
        var localDirection = Vector3.TransformNormal(direction, inverse);
        (int, double)? best = null;
        for (var faceIndex = 0; faceIndex < obj.Faces.Count; faceIndex++)
        {
            var face = obj.Faces[faceIndex];
            for (var i = 1; i + 1 < face.Length; i++)
            {
                if (!RayTriangle(localOrigin, localDirection,
                        obj.Vertices[face[0]], obj.Vertices[face[i]],
                        obj.Vertices[face[i + 1]], out var t))
                    continue;
                var worldHit = obj.TransformPoint(localOrigin + localDirection * t);
                var distance = Vector3.Distance(origin, worldHit);
                if (best == null || distance < best.Value.Item2)
                    best = (faceIndex, distance);
            }
        }
        return best;
    }

    private static bool RayTriangle(Vector3 origin, Vector3 direction, Vector3 a,
        Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        var edge1 = b - a;
        var edge2 = c - a;
        var p = Vector3.Cross(direction, edge2);
        var determinant = Vector3.Dot(edge1, p);
        if (Math.Abs(determinant) < 1e-9f) return false;
        var inverseDeterminant = 1f / determinant;
        var s = origin - a;
        var u = Vector3.Dot(s, p) * inverseDeterminant;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, edge1);
        var v = Vector3.Dot(direction, q) * inverseDeterminant;
        if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(edge2, q) * inverseDeterminant;
        return t > 1e-6f;
    }

    private int? PickVertex(Point point)
    {
        if (ActiveObject is not { } obj) return null;
        var cam = GetCamera();
        int? best = null;
        var bestDistance = 14.0;
        for (var i = 0; i < obj.Vertices.Count; i++)
        {
            if (Project(cam, obj.TransformPoint(obj.Vertices[i])) is not { } p)
                continue;
            var distance = Math.Sqrt(
                Math.Pow(p.X - point.X, 2) + Math.Pow(p.Y - point.Y, 2));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }

    private (int A, int B)? PickEdge(Point point)
    {
        if (ActiveObject is not { } obj) return null;
        var cam = GetCamera();
        (int, int)? best = null;
        var bestDistance = 10.0;
        foreach (var (a, b) in obj.GetEdges())
        {
            if (Project(cam, obj.TransformPoint(obj.Vertices[a])) is not { } pa ||
                Project(cam, obj.TransformPoint(obj.Vertices[b])) is not { } pb)
                continue;
            var distance = PointSegmentDistance(point,
                new Point(pa.X, pa.Y), new Point(pb.X, pb.Y));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = (a, b);
            }
        }
        return best;
    }

    private static double PointSegmentDistance(Point point, Point a, Point b)
    {
        var abx = b.X - a.X;
        var aby = b.Y - a.Y;
        var lengthSq = abx * abx + aby * aby;
        var t = lengthSq > 0
            ? Math.Clamp(((point.X - a.X) * abx + (point.Y - a.Y) * aby) / lengthSq, 0, 1)
            : 0;
        var dx = point.X - (a.X + abx * t);
        var dy = point.Y - (a.Y + aby * t);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private Axis PickGizmoAxis(Point point)
    {
        if (_tool == Tool.Select || _tool == Tool.Rotate) return Axis.None;
        var cam = GetCamera();
        var center = SelectionCenter();
        var length = (float)(_camDistance * 0.16);
        if (Project(cam, center) is not { } centerPoint) return Axis.None;
        var best = Axis.None;
        var bestDistance = 12.0;
        foreach (var (axis, direction) in new[]
                 {
                     (Axis.X, Vector3.UnitX),
                     (Axis.Y, Vector3.UnitY),
                     (Axis.Z, Vector3.UnitZ),
                 })
        {
            if (Project(cam, center + direction * length) is not { } end) continue;
            var distance = PointSegmentDistance(point,
                new Point(centerPoint.X, centerPoint.Y), new Point(end.X, end.Y));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = axis;
            }
        }
        return best;
    }

    // ---------- pointer interaction (Maya style) ----------

    private enum DragKind
    {
        None,
        Orbit,
        Pan,
        Dolly,
        Transform,
        BoxSelect,
        MaybeClick,
    }

    private DragKind _dragKind = DragKind.None;
    private Point _dragStart;
    private Point _dragLast;
    private bool _dragMoved;
    private bool _dragShift;
    private SceneDocument? _dragSnapshot;
    private bool _dragHistoryPushed;
    private Axis _dragAxis = Axis.None;
    private Vector3 _dragCenter;
    private Dictionary<Guid, (Vector3 Position, Vector3 Rotation, Vector3 Scale)>
        _dragObjectStart = new();
    private List<Vector3> _dragVertexStart = new();
    private bool _boxSelecting;
    private Point _boxStart;
    private Point _boxCurrent;

    private Point ToRenderPoint(Point point)
    {
        var scaleX = _viewportBorder.ActualWidth > 0
            ? _renderWidth / _viewportBorder.ActualWidth
            : 1;
        var scaleY = _viewportBorder.ActualHeight > 0
            ? _renderHeight / _viewportBorder.ActualHeight
            : 1;
        return new Point(point.X * scaleX, point.Y * scaleY);
    }

    private void OnViewportPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _root.Focus(FocusState.Programmatic);
        var current = e.GetCurrentPoint(_viewportBorder);
        var point = ToRenderPoint(current.Position);
        var properties = current.Properties;
        var alt = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Menu);
        _dragShift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        _dragStart = point;
        _dragLast = point;
        _dragMoved = false;

        if (alt && properties.IsLeftButtonPressed) _dragKind = DragKind.Orbit;
        else if (alt && properties.IsMiddleButtonPressed) _dragKind = DragKind.Pan;
        else if (alt && properties.IsRightButtonPressed) _dragKind = DragKind.Dolly;
        else if (properties.IsMiddleButtonPressed) _dragKind = DragKind.Pan;
        else if (properties.IsLeftButtonPressed)
        {
            if (_tool == Tool.Select)
            {
                _dragKind = DragKind.BoxSelect;
                _boxStart = point;
                _boxCurrent = point;
            }
            else
            {
                _dragKind = DragKind.Transform;
                BeginTransformDrag(point);
            }
        }
        else if (properties.IsRightButtonPressed)
        {
            _dragKind = DragKind.MaybeClick;
        }
        else
        {
            _dragKind = DragKind.None;
            return;
        }
        _viewportBorder.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void BeginTransformDrag(Point point)
    {
        _dragSnapshot = _scene.Clone();
        _dragHistoryPushed = false;
        _dragAxis = PickGizmoAxis(point);
        if (_dragAxis == Axis.None) _dragAxis = _axisConstraint;
        _dragCenter = SelectionCenter();
        _dragObjectStart = SelectedObjects.ToDictionary(
            o => o.Id, o => (o.Position, o.RotationDegrees, o.Scale));
        _dragVertexStart = ActiveObject?.Vertices.ToList() ?? new List<Vector3>();
    }

    private void OnViewportPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragKind == DragKind.None) return;
        var point = ToRenderPoint(e.GetCurrentPoint(_viewportBorder).Position);
        var dx = point.X - _dragLast.X;
        var dy = point.Y - _dragLast.Y;
        if (Math.Abs(point.X - _dragStart.X) + Math.Abs(point.Y - _dragStart.Y) > 4)
            _dragMoved = true;
        var ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);

        switch (_dragKind)
        {
            case DragKind.Orbit:
                // Maya tumble.
                _camYawDeg -= dx * 0.45;
                _camPitchDeg = Math.Clamp(_camPitchDeg + dy * 0.45, -89, 89);
                RenderViewport();
                break;
            case DragKind.Pan:
            {
                // Maya track.
                var cam = GetCamera();
                var worldPerPixel = 2 * _camDistance *
                    Math.Tan(22.5 * Math.PI / 180.0) / Math.Max(1, _renderHeight);
                _camTarget -= cam.Right * (float)(dx * worldPerPixel);
                _camTarget += cam.Up * (float)(dy * worldPerPixel);
                RenderViewport();
                break;
            }
            case DragKind.Dolly:
                _camDistance = Math.Clamp(
                    _camDistance * Math.Exp((dx + dy) * 0.005), 0.2, 500);
                RenderViewport();
                break;
            case DragKind.BoxSelect:
                _boxCurrent = point;
                _boxSelecting = _dragMoved;
                RenderViewport();
                break;
            case DragKind.Transform:
                if (_dragMoved) ApplyTransformDrag(point, ctrl);
                break;
        }
        _dragLast = point;
        e.Handled = true;
    }

    private void ApplyTransformDrag(Point point, bool snap)
    {
        if (!_dragHistoryPushed && _dragSnapshot != null)
        {
            _history.Push(_dragSnapshot);
            _dragHistoryPushed = true;
            _dirty = true;
        }
        var totalDx = point.X - _dragStart.X;
        var totalDy = point.Y - _dragStart.Y;

        switch (_tool)
        {
            case Tool.Move:
            {
                var delta = MoveDelta(point);
                if (_dragAxis != Axis.None)
                {
                    var axisVector = AxisVector(_dragAxis);
                    delta = axisVector * Vector3.Dot(delta, axisVector);
                }
                if (snap)
                {
                    delta = new Vector3(
                        SnapValue(delta.X, 0.25f),
                        SnapValue(delta.Y, 0.25f),
                        SnapValue(delta.Z, 0.25f));
                }
                ApplyMove(delta);
                break;
            }
            case Tool.Rotate:
            {
                var angle = (float)(totalDx * 0.5);
                if (snap) angle = SnapValue(angle, 15f);
                ApplyRotate(angle, (float)(totalDy * 0.5));
                break;
            }
            case Tool.Scale:
            {
                var factor = (float)Math.Max(0.01, 1 + totalDx * 0.005);
                if (snap) factor = Math.Max(0.1f, SnapValue(factor, 0.1f));
                ApplyScale(factor);
                break;
            }
        }
        RefreshProperties();
        RenderViewport();
        UpdateTitle();
    }

    private static float SnapValue(float value, float step) =>
        MathF.Round(value / step) * step;

    private static Vector3 AxisVector(Axis axis) => axis switch
    {
        Axis.X => Vector3.UnitX,
        Axis.Y => Vector3.UnitY,
        Axis.Z => Vector3.UnitZ,
        _ => Vector3.Zero,
    };

    private Vector3 MoveDelta(Point point)
    {
        var cam = GetCamera();
        var start = PlaneIntersection(cam, _dragStart, _dragCenter);
        var current = PlaneIntersection(cam, point, _dragCenter);
        return current - start;
    }

    private Vector3 PlaneIntersection(Camera cam, Point point, Vector3 planePoint)
    {
        var (origin, direction) = ScreenRay(cam, point);
        var denominator = Vector3.Dot(direction, cam.Forward);
        if (Math.Abs(denominator) < 1e-6f) return planePoint;
        var t = Vector3.Dot(planePoint - origin, cam.Forward) / denominator;
        return origin + direction * t;
    }

    private void ApplyMove(Vector3 worldDelta)
    {
        if (_mode == ComponentMode.Object)
        {
            foreach (var obj in SelectedObjects)
            {
                if (_dragObjectStart.TryGetValue(obj.Id, out var start))
                    obj.Position = start.Position + worldDelta;
            }
        }
        else if (ActiveObject is { } active)
        {
            var localDelta = WorldToLocalDirection(active, worldDelta);
            foreach (var i in SelectedComponentVertices())
            {
                if (i < _dragVertexStart.Count)
                    active.Vertices[i] = _dragVertexStart[i] + localDelta;
            }
        }
    }

    private void ApplyRotate(float angleDegrees, float verticalDegrees)
    {
        if (_mode == ComponentMode.Object)
        {
            foreach (var obj in SelectedObjects)
            {
                if (!_dragObjectStart.TryGetValue(obj.Id, out var start)) continue;
                var rotation = start.Rotation;
                switch (_dragAxis)
                {
                    case Axis.X: rotation.X += angleDegrees; break;
                    case Axis.Y: rotation.Y += angleDegrees; break;
                    case Axis.Z: rotation.Z += angleDegrees; break;
                    default:
                        rotation.Y += angleDegrees;
                        rotation.X += verticalDegrees;
                        break;
                }
                obj.RotationDegrees = rotation;
            }
        }
        else if (ActiveObject is { } active)
        {
            var axisWorld = _dragAxis == Axis.None
                ? Vector3.UnitY
                : AxisVector(_dragAxis);
            var axisLocal = Vector3.Normalize(
                WorldToLocalDirection(active, axisWorld));
            var centerLocal = active.Vertices.Count > 0
                ? WorldToLocalPoint(active, _dragCenter)
                : Vector3.Zero;
            var quaternion = Quaternion.CreateFromAxisAngle(axisLocal,
                angleDegrees * MathF.PI / 180f);
            foreach (var i in SelectedComponentVertices())
            {
                if (i >= _dragVertexStart.Count) continue;
                active.Vertices[i] = centerLocal +
                    Vector3.Transform(_dragVertexStart[i] - centerLocal, quaternion);
            }
        }
    }

    private void ApplyScale(float factor)
    {
        if (_mode == ComponentMode.Object)
        {
            foreach (var obj in SelectedObjects)
            {
                if (!_dragObjectStart.TryGetValue(obj.Id, out var start)) continue;
                var scale = start.Scale;
                switch (_dragAxis)
                {
                    case Axis.X: scale.X *= factor; break;
                    case Axis.Y: scale.Y *= factor; break;
                    case Axis.Z: scale.Z *= factor; break;
                    default: scale *= factor; break;
                }
                obj.Scale = scale;
            }
        }
        else if (ActiveObject is { } active)
        {
            var centerLocal = WorldToLocalPoint(active, _dragCenter);
            foreach (var i in SelectedComponentVertices())
            {
                if (i >= _dragVertexStart.Count) continue;
                var offset = _dragVertexStart[i] - centerLocal;
                offset = _dragAxis switch
                {
                    Axis.X => new Vector3(offset.X * factor, offset.Y, offset.Z),
                    Axis.Y => new Vector3(offset.X, offset.Y * factor, offset.Z),
                    Axis.Z => new Vector3(offset.X, offset.Y, offset.Z * factor),
                    _ => offset * factor,
                };
                active.Vertices[i] = centerLocal + offset;
            }
        }
    }

    private static Vector3 WorldToLocalDirection(MeshObject obj, Vector3 world)
    {
        var matrix = obj.WorldMatrix();
        if (!Matrix4x4.Invert(matrix, out var inverse)) return world;
        return Vector3.TransformNormal(world, inverse);
    }

    private static Vector3 WorldToLocalPoint(MeshObject obj, Vector3 world)
    {
        var matrix = obj.WorldMatrix();
        if (!Matrix4x4.Invert(matrix, out var inverse)) return world;
        return Vector3.Transform(world, inverse);
    }

    private void OnViewportPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = ToRenderPoint(e.GetCurrentPoint(_viewportBorder).Position);
        var kind = _dragKind;
        _dragKind = DragKind.None;
        _viewportBorder.ReleasePointerCapture(e.Pointer);

        switch (kind)
        {
            case DragKind.BoxSelect:
                _boxSelecting = false;
                if (_dragMoved) ApplyBoxSelection();
                else ClickSelect(point, _dragShift);
                RefreshAll();
                break;
            case DragKind.Transform:
                if (!_dragMoved) ClickSelect(point, _dragShift);
                RefreshAll();
                break;
            case DragKind.MaybeClick:
                if (!_dragMoved)
                {
                    var flyout = BuildViewportFlyout();
                    flyout.ShowAt(_viewportBorder,
                        new FlyoutShowOptions
                        {
                            Position = e.GetCurrentPoint(_viewportBorder).Position,
                        });
                }
                break;
        }
        _dragSnapshot = null;
        e.Handled = true;
    }

    private void ClickSelect(Point point, bool additive)
    {
        if (_mode == ComponentMode.Object)
        {
            if (PickObject(point) is { } hit)
            {
                if (additive && _selectedObjects.Contains(hit.Object.Id))
                {
                    _selectedObjects.Remove(hit.Object.Id);
                    if (_activeObjectId == hit.Object.Id)
                        _activeObjectId = _selectedObjects.FirstOrDefault();
                    if (_selectedObjects.Count == 0) _activeObjectId = null;
                }
                else
                {
                    SelectObject(hit.Object.Id, additive);
                }
            }
            else if (!additive)
            {
                _selectedObjects.Clear();
                _activeObjectId = null;
                ClearComponentSelection();
            }
            return;
        }

        // Component modes.
        var handled = false;
        switch (_mode)
        {
            case ComponentMode.Vertex:
                if (PickVertex(point) is { } vertex)
                {
                    ToggleSelection(_selectedVertices, vertex, additive);
                    handled = true;
                }
                break;
            case ComponentMode.Edge:
                if (PickEdge(point) is { } edge)
                {
                    ToggleSelection(_selectedEdges, edge, additive);
                    handled = true;
                }
                break;
            case ComponentMode.Face:
                if (ActiveObject is { } active)
                {
                    var cam = GetCamera();
                    var (origin, direction) = ScreenRay(cam, point);
                    if (PickMesh(active, origin, direction) is { } faceHit)
                    {
                        ToggleSelection(_selectedFaces, faceHit.Face, additive);
                        handled = true;
                    }
                }
                break;
        }
        if (!handled)
        {
            // Clicking another object switches the active object.
            if (PickObject(point) is { } hit && hit.Object.Id != _activeObjectId)
            {
                SelectObject(hit.Object.Id, additive: false);
            }
            else if (!additive)
            {
                ClearComponentSelection();
            }
        }
    }

    private static void ToggleSelection<T>(HashSet<T> selection, T item, bool additive)
    {
        if (!additive)
        {
            var wasOnly = selection.Count == 1 && selection.Contains(item);
            selection.Clear();
            if (!wasOnly) selection.Add(item);
        }
        else if (!selection.Remove(item))
        {
            selection.Add(item);
        }
    }

    private void ApplyBoxSelection()
    {
        var minX = Math.Min(_boxStart.X, _boxCurrent.X);
        var maxX = Math.Max(_boxStart.X, _boxCurrent.X);
        var minY = Math.Min(_boxStart.Y, _boxCurrent.Y);
        var maxY = Math.Max(_boxStart.Y, _boxCurrent.Y);
        bool Inside(Point p) => p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY;
        var cam = GetCamera();

        if (_mode == ComponentMode.Object)
        {
            if (!_dragShift) _selectedObjects.Clear();
            foreach (var obj in _scene.Objects)
            {
                if (!obj.Visible) continue;
                if (Project(cam, obj.CenterWorld()) is { } p &&
                    Inside(new Point(p.X, p.Y)))
                {
                    _selectedObjects.Add(obj.Id);
                    _activeObjectId = obj.Id;
                }
            }
            return;
        }
        if (ActiveObject is not { } active) return;
        switch (_mode)
        {
            case ComponentMode.Vertex:
                if (!_dragShift) _selectedVertices.Clear();
                for (var i = 0; i < active.Vertices.Count; i++)
                {
                    if (Project(cam, active.TransformPoint(active.Vertices[i]))
                            is { } p && Inside(new Point(p.X, p.Y)))
                        _selectedVertices.Add(i);
                }
                break;
            case ComponentMode.Edge:
                if (!_dragShift) _selectedEdges.Clear();
                foreach (var (a, b) in active.GetEdges())
                {
                    var mid = (active.Vertices[a] + active.Vertices[b]) * 0.5f;
                    if (Project(cam, active.TransformPoint(mid)) is { } p &&
                        Inside(new Point(p.X, p.Y)))
                        _selectedEdges.Add((a, b));
                }
                break;
            case ComponentMode.Face:
                if (!_dragShift) _selectedFaces.Clear();
                for (var i = 0; i < active.Faces.Count; i++)
                {
                    var center = active.TransformPoint(active.FaceCenterLocal(i));
                    if (Project(cam, center) is { } p && Inside(new Point(p.X, p.Y)))
                        _selectedFaces.Add(i);
                }
                break;
        }
    }

    private void OnViewportPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(_viewportBorder).Properties.MouseWheelDelta;
        // Maya dolly.
        _camDistance = Math.Clamp(_camDistance * Math.Exp(-delta * 0.0012), 0.2, 500);
        RenderViewport();
        e.Handled = true;
    }

    // ---------- keyboard (Maya hotkeys) ----------

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement() is TextBox or NumberBox) return;
        var ctrl = e.KeyStatus.IsMenuKeyDown == false &&
            (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(
                VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down));

        switch (e.Key)
        {
            case VirtualKey.Z when ctrl:
                Undo();
                break;
            case VirtualKey.Y when ctrl:
                Redo();
                break;
            case VirtualKey.D when ctrl:
                DuplicateSelected();
                break;
            case VirtualKey.S when ctrl:
                _ = SaveProjectAsync(saveAs: false);
                break;
            case VirtualKey.O when ctrl:
                _ = OpenAsync();
                break;
            case VirtualKey.N when ctrl:
                _ = NewSceneAsync();
                break;
            case VirtualKey.Q:
                SelectTool(Tool.Select);
                break;
            case VirtualKey.W:
                SelectTool(Tool.Move);
                break;
            case VirtualKey.E:
                SelectTool(Tool.Rotate);
                break;
            case VirtualKey.R:
                SelectTool(Tool.Scale);
                break;
            case VirtualKey.F:
                FrameSelection();
                break;
            case VirtualKey.A:
                FrameAll();
                break;
            case VirtualKey.F8:
                SetComponentMode(ComponentMode.Object);
                break;
            case VirtualKey.F9:
                SetComponentMode(ComponentMode.Vertex);
                break;
            case VirtualKey.F10:
                SetComponentMode(ComponentMode.Edge);
                break;
            case VirtualKey.F11:
                SetComponentMode(ComponentMode.Face);
                break;
            case VirtualKey.Number4:
                _shading = ShadingMode.Wireframe;
                RenderViewport();
                break;
            case VirtualKey.Number5:
                _shading = ShadingMode.Solid;
                RenderViewport();
                break;
            case VirtualKey.Number6:
                _shading = ShadingMode.Material;
                RenderViewport();
                break;
            case VirtualKey.X:
                _axisConstraint = _axisConstraint == Axis.X ? Axis.None : Axis.X;
                RenderViewport();
                UpdateStatus();
                break;
            case VirtualKey.Y:
                _axisConstraint = _axisConstraint == Axis.Y ? Axis.None : Axis.Y;
                RenderViewport();
                UpdateStatus();
                break;
            case VirtualKey.Z:
                _axisConstraint = _axisConstraint == Axis.Z ? Axis.None : Axis.Z;
                RenderViewport();
                UpdateStatus();
                break;
            case VirtualKey.Delete:
                DeleteSelected();
                break;
            case VirtualKey.Escape:
                if (_dragKind == DragKind.Transform && _dragSnapshot != null &&
                    _dragHistoryPushed)
                {
                    _scene = _dragSnapshot;
                    _dragKind = DragKind.None;
                    RefreshAll();
                }
                else
                {
                    _axisConstraint = Axis.None;
                    RenderViewport();
                    UpdateStatus();
                }
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Undo()
    {
        if (_history.Undo(_scene) is { } previous)
        {
            _scene = previous;
            PruneSelection();
            _dirty = true;
            RefreshAll();
        }
    }

    private void Redo()
    {
        if (_history.Redo(_scene) is { } next)
        {
            _scene = next;
            PruneSelection();
            _dirty = true;
            RefreshAll();
        }
    }

    private void PruneSelection()
    {
        _selectedObjects.RemoveWhere(id => _scene.Find(id) == null);
        if (_activeObjectId is { } id && _scene.Find(id) == null)
            _activeObjectId = _selectedObjects.FirstOrDefault();
        if (_selectedObjects.Count == 0) _activeObjectId = null;
        ClearComponentSelection();
    }
}
