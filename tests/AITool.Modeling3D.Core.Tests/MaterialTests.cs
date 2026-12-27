using AITool.Modeling3D.Core;
using Xunit;

namespace AITool.Modeling3D.Core.Tests;

public class MaterialTests
{
    [Fact]
    public void FaceMaterialAssignmentSurvivesRoundTrips()
    {
        var scene = new SceneDocument();
        var cube = Primitives.Cube("Cube");
        scene.Objects.Add(cube);
        scene.EnsureMaterials();
        var red = scene.CreateMaterial("Red", 1, 0, 0);
        cube.MaterialSlots.Add(red.Id);
        cube.AssignSlotToFaces(1, new[] { 0, 1, 2 });

        var loaded = ProjectFile.LoadFromString(ProjectFile.SaveToString(scene));
        Assert.Equal(2, loaded.Materials.Count);
        Assert.Equal(new[] { 1, 1, 1, 0, 0, 0 },
            loaded.Objects[0].FaceMaterialSlots);
        Assert.Equal("Red",
            loaded.SlotMaterial(loaded.Objects[0], 1).Name);

        var imported = Fbx.Import(Fbx.ExportBinary(scene));
        Assert.Equal(2, imported.Materials.Count);
        Assert.Equal(new[] { 1, 1, 1, 0, 0, 0 },
            imported.Objects[0].FaceMaterialSlots);
    }

    [Fact]
    public void MirrorDuplicatesFaceMaterialSlots()
    {
        var scene = new SceneDocument();
        var cube = Primitives.Cube("Cube");
        scene.Objects.Add(cube);
        scene.EnsureMaterials();
        var red = scene.CreateMaterial("Red", 1, 0, 0);
        cube.MaterialSlots.Add(red.Id);
        cube.AssignSlotToFaces(1, new[] { 0 });
        cube.Modifiers.Add(new MirrorModifier());
        var evaluated = ModifierEvaluation.Evaluate(cube);
        Assert.Equal(12, evaluated.FaceMaterialSlots.Count);
        Assert.Equal(1, evaluated.FaceMaterialSlots[0]);
        Assert.Equal(1, evaluated.FaceMaterialSlots[6]);
    }
}
