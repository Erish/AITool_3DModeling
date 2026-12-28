using System.Numerics;
using AITool.Modeling3D.Core;
using Xunit;

namespace AITool.Modeling3D.Core.Tests;

public class CoreTests
{
    [Fact]
    public void CubeHasOutwardNormals()
    {
        var cube = Primitives.Cube();
        Assert.Equal(8, cube.Vertices.Count);
        Assert.Equal(6, cube.Faces.Count);
        for (var i = 0; i < cube.Faces.Count; i++)
        {
            var normal = cube.FaceNormalLocal(i);
            var center = cube.FaceCenterLocal(i);
            Assert.True(Vector3.Dot(normal, center) > 0.49f,
                $"face {i} normal {normal} center {center}");
        }
    }

    [Theory]
    [InlineData("sphere")]
    [InlineData("cylinder")]
    [InlineData("cone")]
    [InlineData("capsule")]
    [InlineData("pyramid")]
    public void PrimitiveNormalsPointOutward(string kind)
    {
        var mesh = kind switch
        {
            "sphere" => Primitives.Sphere(),
            "cylinder" => Primitives.Cylinder(),
            "cone" => Primitives.Cone(),
            "torus" => Primitives.Torus(),
            "capsule" => Primitives.Capsule(),
            _ => Primitives.Pyramid(),
        };
        Assert.NotEmpty(mesh.Faces);
        var centroid = Vector3.Zero;
        foreach (var v in mesh.Vertices) centroid += v;
        centroid /= mesh.Vertices.Count;
        var outward = 0;
        for (var i = 0; i < mesh.Faces.Count; i++)
        {
            var dot = Vector3.Dot(mesh.FaceNormalLocal(i),
                mesh.FaceCenterLocal(i) - centroid);
            if (dot > 0) outward++;
        }
        // Capsule/pyramid centroids are approximate; require a strong majority.
        Assert.True(outward >= mesh.Faces.Count * 0.9,
            $"{kind}: {outward}/{mesh.Faces.Count} faces outward");
    }

    [Fact]
    public void TorusAndPlaneNormalsPointOutward()
    {
        var torus = Primitives.Torus(majorRadius: 0.4f, minorRadius: 0.15f);
        for (var i = 0; i < torus.Faces.Count; i++)
        {
            var center = torus.FaceCenterLocal(i);
            // Closest point on the major circle (XZ plane, radius 0.4).
            var radial = new Vector3(center.X, 0, center.Z);
            var tubeCenter = radial.LengthSquared() > 1e-9f
                ? Vector3.Normalize(radial) * 0.4f
                : Vector3.Zero;
            Assert.True(Vector3.Dot(torus.FaceNormalLocal(i), center - tubeCenter) > 0,
                $"torus face {i}");
        }
        var plane = Primitives.Plane();
        Assert.True(plane.FaceNormalLocal(0).Y > 0.99f);
    }

    [Fact]
    public void ExtrudeTopFaceOfCube()
    {
        var cube = Primitives.Cube();
        var top = Enumerable.Range(0, cube.Faces.Count)
            .First(i => cube.FaceNormalLocal(i).Y > 0.9f);
        var caps = MeshOps.ExtrudeFaces(cube, new[] { top }, 0.5f);
        Assert.Single(caps);
        Assert.Equal(12, cube.Vertices.Count);
        Assert.Equal(10, cube.Faces.Count); // 6 - 1 cap replaced + 4 walls + cap
        var maxY = cube.Vertices.Max(v => v.Y);
        Assert.Equal(1.0f, maxY, precision: 5);
    }

    [Fact]
    public void SubdivideCube()
    {
        var cube = Primitives.Cube();
        MeshOps.Subdivide(cube);
        Assert.Equal(24, cube.Faces.Count);
        Assert.All(cube.Faces, f => Assert.Equal(4, f.Length));
    }

    [Fact]
    public void MergeByDistanceSphereSeam()
    {
        var sphere = Primitives.Sphere(segments: 8, rings: 4);
        var before = sphere.Vertices.Count;
        var removed = MeshOps.MergeByDistance(sphere, 0.001f);
        Assert.True(removed > 0);
        Assert.Equal(before - removed, sphere.Vertices.Count);
    }

    [Fact]
    public void HistoryUndoRedo()
    {
        var scene = new SceneDocument();
        scene.Objects.Add(Primitives.Cube());
        var history = new History();
        history.Push(scene, "作成", "sel-before");
        history.SetCurrentState("sel-after");
        scene.Objects.Add(Primitives.Sphere());
        Assert.True(history.TryUndo(scene, "sel-after",
            out var undone, out var undoneState));
        Assert.Single(undone.Objects);
        Assert.Equal("sel-before", undoneState);
        Assert.True(history.TryRedo(undone, undoneState,
            out var redone, out var redoneState));
        Assert.Equal(2, redone.Objects.Count);
        Assert.Equal("sel-after", redoneState);
    }

    [Fact]
    public void ProjectRoundTrip()
    {
        var scene = new SceneDocument { Name = "Test" };
        var cube = Primitives.Cube("Box");
        cube.Position = new Vector3(1, 2, 3);
        cube.RotationDegrees = new Vector3(10, 20, 30);
        cube.Material.R = 0.25;
        scene.Objects.Add(cube);

        var loaded = ProjectFile.LoadFromString(ProjectFile.SaveToString(scene));
        Assert.Equal("Test", loaded.Name);
        var box = Assert.Single(loaded.Objects);
        Assert.Equal("Box", box.Name);
        Assert.Equal(cube.Position, box.Position);
        Assert.Equal(cube.RotationDegrees, box.RotationDegrees);
        Assert.Equal(8, box.Vertices.Count);
        Assert.Equal(0.25, box.Material.R, precision: 10);
    }

    private static SceneDocument SampleScene()
    {
        var scene = new SceneDocument { Name = "Sample" };
        var cube = Primitives.Cube("Box");
        cube.Position = new Vector3(1.5f, 0.5f, -2f);
        cube.RotationDegrees = new Vector3(15, 40, -10);
        cube.Scale = new Vector3(1, 2, 1);
        cube.Material = new MaterialDef { Name = "Red", R = 1, G = 0.2, B = 0.1 };
        scene.Objects.Add(cube);
        var sphere = Primitives.Sphere("Ball", segments: 12, rings: 8);
        sphere.Position = new Vector3(-2, 1, 0);
        scene.Objects.Add(sphere);
        return scene;
    }

    [Fact]
    public void FbxBinaryRoundTrip()
    {
        var scene = SampleScene();
        var bytes = Fbx.ExportBinary(scene);
        Assert.Equal("Kaydara FBX Binary", System.Text.Encoding.ASCII.GetString(bytes, 0, 18));

        var loaded = Fbx.Import(bytes);
        Assert.Equal(2, loaded.Objects.Count);
        var box = loaded.Objects.First(o => o.Name == "Box");
        Assert.Equal(8, box.Vertices.Count);
        Assert.Equal(6, box.Faces.Count);
        AssertVectorClose(scene.Objects[0].Position, box.Position, 0.001f);
        AssertVectorClose(scene.Objects[0].Scale, box.Scale, 0.001f);
        // Rotation may come back as an equivalent Euler triple; compare matrices.
        AssertRotationEquivalent(scene.Objects[0], box);
        Assert.Equal(1.0, box.Material.R, precision: 6);
        Assert.Equal("Red", box.Material.Name);
        // Vertices preserved (Unity coordinates after the mirror round trip).
        for (var i = 0; i < 8; i++)
            AssertVectorClose(scene.Objects[0].Vertices[i], box.Vertices[i], 0.0001f);
        // Winding preserved: normals still outward.
        for (var i = 0; i < box.Faces.Count; i++)
            Assert.True(Vector3.Dot(box.FaceNormalLocal(i), box.FaceCenterLocal(i)) > 0);
    }

    [Fact]
    public void FbxAsciiRoundTrip()
    {
        var scene = SampleScene();
        var ascii = Fbx.ExportAscii(scene);
        Assert.Contains("FBX 7.4.0", ascii);
        var loaded = Fbx.ImportFromString(ascii);
        Assert.Equal(2, loaded.Objects.Count);
        var box = loaded.Objects.First(o => o.Name == "Box");
        AssertVectorClose(scene.Objects[0].Position, box.Position, 0.001f);
        AssertRotationEquivalent(scene.Objects[0], box);
        for (var i = 0; i < 8; i++)
            AssertVectorClose(scene.Objects[0].Vertices[i], box.Vertices[i], 0.0001f);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(90, 0, 0)]
    [InlineData(0, 90, 0)]
    [InlineData(0, 0, 90)]
    [InlineData(30, 45, 60)]
    [InlineData(-120, 10, 170)]
    public void RotationConversionRoundTrip(float x, float y, float z)
    {
        var original = new MeshObject { RotationDegrees = new Vector3(x, y, z) };
        var fbxEuler = Fbx.UnityEulerToFbxEuler(original.RotationDegrees);
        var back = new MeshObject
        {
            RotationDegrees = Fbx.FbxEulerToUnityEuler(fbxEuler),
        };
        AssertRotationEquivalent(original, back);
    }

    private static void AssertRotationEquivalent(MeshObject a, MeshObject b)
    {
        foreach (var direction in new[]
                 { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, new Vector3(1, 2, 3) })
        {
            AssertVectorClose(a.TransformDirection(direction),
                b.TransformDirection(direction), 0.001f);
        }
    }

    private static void AssertVectorClose(Vector3 expected, Vector3 actual, float tolerance)
    {
        Assert.True(Vector3.Distance(expected, actual) <= tolerance,
            $"expected {expected}, actual {actual}");
    }
}
