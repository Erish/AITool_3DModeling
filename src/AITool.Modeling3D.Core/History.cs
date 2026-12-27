namespace AITool.Modeling3D.Core;

/// <summary>Snapshot-based undo/redo for the whole scene.</summary>
public sealed class History
{
    private readonly List<SceneDocument> _undo = new();
    private readonly List<SceneDocument> _redo = new();
    private readonly int _capacity;

    public History(int capacity = 60) => _capacity = Math.Max(1, capacity);

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Records the state before a change. Call before mutating.</summary>
    public void Push(SceneDocument current)
    {
        _undo.Add(current.Clone());
        if (_undo.Count > _capacity) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public SceneDocument? Undo(SceneDocument current)
    {
        if (_undo.Count == 0) return null;
        _redo.Add(current.Clone());
        var state = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        return state;
    }

    public SceneDocument? Redo(SceneDocument current)
    {
        if (_redo.Count == 0) return null;
        _undo.Add(current.Clone());
        var state = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        return state;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
