namespace AITool.Modeling3D.Core;

/// <summary>
/// Snapshot-based undo/redo for the whole scene, with a label per state
/// so the history panel can list and jump between states.
/// </summary>
public sealed class History
{
    private readonly List<(SceneDocument Scene, string Label)> _undo = new();
    private readonly List<(SceneDocument Scene, string Label)> _redo = new();
    private int _capacity;
    private string _currentLabel = "初期状態";

    public History(int capacity = 60) => _capacity = Math.Max(1, capacity);

    /// <summary>Maximum undo states kept; shrinking trims the oldest.</summary>
    public int Capacity
    {
        get => _capacity;
        set
        {
            _capacity = Math.Max(1, value);
            while (_undo.Count > _capacity) _undo.RemoveAt(0);
        }
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>
    /// Records the state before a change. Call before mutating;
    /// <paramref name="label"/> names the action about to happen.
    /// </summary>
    public void Push(SceneDocument current, string label = "操作")
    {
        _undo.Add((current.Clone(), _currentLabel));
        if (_undo.Count > _capacity) _undo.RemoveAt(0);
        _currentLabel = label;
        _redo.Clear();
    }

    /// <summary>Renames the current state's label (after the action ran).</summary>
    public void RenameCurrent(string label) => _currentLabel = label;

    public SceneDocument? Undo(SceneDocument current)
    {
        if (_undo.Count == 0) return null;
        _redo.Add((current.Clone(), _currentLabel));
        var (state, label) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _currentLabel = label;
        return state;
    }

    public SceneDocument? Redo(SceneDocument current)
    {
        if (_redo.Count == 0) return null;
        _undo.Add((current.Clone(), _currentLabel));
        var (state, label) = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _currentLabel = label;
        return state;
    }

    /// <summary>
    /// All states in chronological order: past states, the current
    /// state (at <see cref="CurrentIndex"/>), then redoable states.
    /// </summary>
    public IReadOnlyList<string> Entries =>
        _undo.Select(e => e.Label)
            .Append(_currentLabel)
            .Concat(_redo.AsEnumerable().Reverse().Select(e => e.Label))
            .ToList();

    public int CurrentIndex => _undo.Count;

    /// <summary>Jumps to the state at <paramref name="index"/> in Entries.</summary>
    public SceneDocument? JumpTo(SceneDocument current, int index)
    {
        SceneDocument? state = null;
        while (CurrentIndex > index && Undo(current) is { } undone)
        {
            current = undone;
            state = undone;
        }
        while (CurrentIndex < index && Redo(current) is { } redone)
        {
            current = redone;
            state = redone;
        }
        return state;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _currentLabel = "初期状態";
    }
}
