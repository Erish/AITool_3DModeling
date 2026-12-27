using AITool.Modeling3D.Core;
using Xunit;

namespace AITool.Modeling3D.Core.Tests;

public class PluginTests
{
    [Fact]
    public void PluginRegistersOperatorAndBuildsScene()
    {
        var directory = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "test_plugin.py"), """
                def build(api):
                    cube = api.create_primitive("cube", "PyCube")
                    cube.position = (1, 2, 3)
                    cube.add_mirror("X")
                    verts = [(-1,0,-1),(1,0,-1),(1,0,1),(-1,0,1),(0,2,0)]
                    faces = [(3,2,1,0),(0,1,4),(1,2,4),(2,3,4),(3,0,4)]
                    api.add_mesh("PyMesh", verts, faces)

                def register(api):
                    api.register_operator("build", build)
                """);

            var scene = new SceneDocument();
            MeshObject? active = null;
            PluginApi MakeApi() => new(
                () => scene,
                () => active,
                () => active == null
                    ? new List<MeshObject>()
                    : new List<MeshObject> { active },
                obj => active = obj,
                _ => { });
            var host = new PluginHost(MakeApi, _ => { });
            host.LoadDirectory(directory.FullName);

            Assert.Empty(host.Errors);
            var op = Assert.Single(host.Operators);
            host.RunOperator(op);
            Assert.Equal(2, scene.Objects.Count);
            Assert.Equal(1f, scene.Objects[0].Position.X);
            Assert.Single(scene.Objects[0].Modifiers);
            Assert.Equal("PyMesh", active?.Name);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
