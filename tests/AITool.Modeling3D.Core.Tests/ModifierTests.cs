using System.Numerics;
using AITool.Modeling3D.Core;
using Xunit;

namespace AITool.Modeling3D.Core.Tests;

public class ModifierTests
{
    private static MeshObject HalfCube()
    {
        var cube = Primitives.Cube("Half");
        for (var i = 0; i < cube.Vertices.Count; i++)
            cube.Vertices[i] += new Vector3(0.5f, 0, 0);
        return cube;
    }

    [Fact]
    public void MirrorWeldsPlaneVerticesAndKeepsOutwardNormals()
    {
        var cube = HalfCube();
        cube.Modifiers.Add(new MirrorModifier { MirrorAxis = Axis.X });
        var evaluated = ModifierEvaluation.Evaluate(cube);
        Assert.Equal(12, evaluated.Vertices.Count);
        Assert.Equal(12, evaluated.Faces.Count);
        Assert.Equal(-1f, evaluated.Vertices.Min(v => v.X));
        Assert.Equal(1f, evaluated.Vertices.Max(v => v.X));
        for (var f = 0; f < evaluated.Faces.Count; f++)
        {
            var center = Vector3.Zero;
            foreach (var i in evaluated.Faces[f]) center += evaluated.Vertices[i];
            center /= evaluated.Faces[f].Length;
            if (Math.Abs(center.X) > 0.01f)
                Assert.True(Vector3.Dot(evaluated.FaceNormal(f), center) > 0);
        }
        // Base mesh is untouched (non-destructive).
        Assert.Equal(8, cube.Vertices.Count);
    }

    [Fact]
    public void DisabledModifierIsSkipped()
    {
        var cube = HalfCube();
        cube.Modifiers.Add(new MirrorModifier { Enabled = false });
        Assert.Equal(8, ModifierEvaluation.Evaluate(cube).Vertices.Count);
    }

    [Fact]
    public void ApplyBakesAndRemovesModifier()
    {
        var cube = HalfCube();
        var mirror = new MirrorModifier();
        cube.Modifiers.Add(mirror);
        ModifierEvaluation.ApplyToBase(cube, mirror);
        Assert.Empty(cube.Modifiers);
        Assert.Equal(12, cube.Vertices.Count);
    }

    [Fact]
    public void ModifiersSurviveProjectRoundTripAndFbxExport()
    {
        var scene = new SceneDocument();
        var cube = HalfCube();
        cube.Modifiers.Add(new MirrorModifier { MirrorAxis = Axis.Z });
        scene.Objects.Add(cube);

        var loaded = ProjectFile.LoadFromString(ProjectFile.SaveToString(scene));
        var modifier = Assert.IsType<MirrorModifier>(
            Assert.Single(loaded.Objects[0].Modifiers));
        Assert.Equal(Axis.Z, modifier.MirrorAxis);

        var imported = Fbx.Import(Fbx.ExportBinary(scene));
        Assert.Equal(12, imported.Objects[0].Vertices.Count);
    }
}
