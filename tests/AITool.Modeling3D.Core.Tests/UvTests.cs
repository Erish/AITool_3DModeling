using System.Numerics;
using AITool.Modeling3D.Core;
using Xunit;

namespace AITool.Modeling3D.Core.Tests;

public class UvTests
{
    [Fact]
    public void BoxProjectionNormalizesIntoUnitSquare()
    {
        var cube = Primitives.Cube("Cube");
        cube.Uvs.Clear();
        UvOps.BoxProject(cube);
        Assert.Equal(cube.Vertices.Count, cube.Uvs.Count);
        Assert.All(cube.Uvs, uv =>
        {
            Assert.InRange(uv.X, 0f, 1f);
            Assert.InRange(uv.Y, 0f, 1f);
        });
    }

    [Fact]
    public void PlanarProjectionAndRotate()
    {
        var plane = Primitives.Plane("Plane");
        UvOps.PlanarProjectTop(plane);
        Assert.All(plane.Uvs, uv =>
        {
            Assert.InRange(uv.X, 0f, 1f);
            Assert.InRange(uv.Y, 0f, 1f);
        });
        var before = plane.Uvs[0];
        UvOps.Rotate(plane, new[] { 0 }, 90f);
        Assert.NotEqual(before, plane.Uvs[0]);
    }
}
