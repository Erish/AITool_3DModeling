using AITool.Modeling3D.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AITool.Modeling3D;

/// <summary>
/// Material editing: scene material library (create/duplicate/delete,
/// rename, color), per-object material slots, and assignment to the
/// whole object or to selected faces (Blender-style).
/// </summary>
public sealed partial class MainWindow
{
    private StackPanel _materialList = null!;
    private StackPanel _slotList = null!;
    private TextBox _materialNameBox = null!;
    private Guid? _selectedMaterialId;
    private int _selectedSlotIndex;
    private string _lastFaceSelectionKey = "";

    private MaterialDef? SelectedMaterial =>
        _selectedMaterialId is { } id ? _scene.FindMaterial(id) : null;

    private void BuildMaterialPanel(StackPanel page)
    {
        page.Children.Add(new TextBlock
            { Text = "マテリアルライブラリ", FontSize = 13 });
        _materialList = new StackPanel { Spacing = 2 };
        page.Children.Add(_materialList);

        var libraryActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
        };
        libraryActions.Children.Add(SmallMaterialButton("新規作成",
            CreateMaterialFromPanel));
        libraryActions.Children.Add(SmallMaterialButton("複製",
            DuplicateSelectedMaterial));
        libraryActions.Children.Add(SmallMaterialButton("削除",
            DeleteSelectedMaterial));
        page.Children.Add(libraryActions);

        _materialNameBox = new TextBox { Header = "マテリアル名", FontSize = 12 };
        _materialNameBox.LostFocus += (_, _) => RenameSelectedMaterial();
        _materialNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
                RenameSelectedMaterial();
        };
        page.Children.Add(_materialNameBox);

        var materialRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 6, 0, 0),
        };
        materialRow.Children.Add(new TextBlock
        {
            Text = "マテリアル色:",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
        });
        _materialSwatch = new Border
        {
            Width = 44,
            Height = 24,
            BorderBrush = Brush(120, 120, 120),
            BorderThickness = new Thickness(1),
        };
        _materialSwatch.PointerPressed += (_, _) => ShowMaterialColorPicker();
        materialRow.Children.Add(_materialSwatch);
        page.Children.Add(materialRow);

        page.Children.Add(new TextBlock
        {
            Text = "オブジェクトのマテリアルスロット",
            FontSize = 13,
            Margin = new Thickness(0, 10, 0, 0),
        });
        _slotList = new StackPanel { Spacing = 2 };
        page.Children.Add(_slotList);
        var slotActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
        };
        slotActions.Children.Add(SmallMaterialButton("スロット追加",
            AddSelectedMaterialAsSlot));
        slotActions.Children.Add(SmallMaterialButton("スロット削除",
            RemoveSelectedSlot));
        page.Children.Add(slotActions);

        var assignActions = new StackPanel { Spacing = 4 };
        var assignObject = new Button
        {
            Content = "オブジェクト全体へ割り当て",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        assignObject.Click += (_, _) => AssignMaterialToObject();
        assignActions.Children.Add(assignObject);
        var assignFaces = new Button
        {
            Content = "選択フェースへ割り当て",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        assignFaces.Click += (_, _) => AssignMaterialToSelectedFaces();
        assignActions.Children.Add(assignFaces);
        page.Children.Add(assignActions);

        _smoothToggle = new ToggleSwitch
        {
            Header = "スムーズシェーディング",
            FontSize = 12,
        };
        _smoothToggle.Toggled += (_, _) =>
        {
            if (_refreshingPanel || ActiveObject is not { } obj || obj.Locked)
                return;
            Execute(() => obj.SmoothShading = _smoothToggle.IsOn);
        };
        page.Children.Add(_smoothToggle);
    }

    private Button SmallMaterialButton(string text, Action onClick)
    {
        var button = new Button { Content = text, FontSize = 11 };
        button.Click += (_, _) => onClick();
        return button;
    }

    private static SolidColorBrush MaterialBrush(MaterialDef material) =>
        new(Color.FromArgb(255,
            (byte)(Math.Clamp(material.R, 0, 1) * 255),
            (byte)(Math.Clamp(material.G, 0, 1) * 255),
            (byte)(Math.Clamp(material.B, 0, 1) * 255)));

    private Border MaterialRow(MaterialDef material, string label,
        bool selected, Action onSelect)
    {
        var row = new Grid
        {
            ColumnSpacing = 6,
            Padding = new Thickness(4, 2, 4, 2),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = selected
                ? FluentTheme.Accent
                : FluentTheme.CardStroke(
                    _root.ActualTheme == ElementTheme.Dark),
            Background = FluentTheme.CardBackground(
                _root.ActualTheme == ElementTheme.Dark),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(20) });
        row.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        var swatch = new Border
        {
            Width = 18,
            Height = 14,
            Background = MaterialBrush(material),
            BorderBrush = Brush(120, 120, 120),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(swatch, 0);
        row.Children.Add(swatch);
        var text = new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        row.PointerPressed += (_, _) => onSelect();
        return new Border { Child = row };
    }

    private void RefreshMaterialPanel(MeshObject? obj)
    {
        if (_materialList == null) return;
        _scene.EnsureMaterials();
        SyncSlotSelectionToFaceSelection(obj);
        if (SelectedMaterial == null && _scene.Materials.Count > 0)
        {
            _selectedMaterialId = obj is { MaterialSlots.Count: > 0 }
                ? obj.MaterialSlots[0]
                : _scene.Materials[0].Id;
        }

        _materialList.Children.Clear();
        foreach (var material in _scene.Materials)
        {
            var captured = material;
            _materialList.Children.Add(MaterialRow(material, material.Name,
                material.Id == _selectedMaterialId,
                () =>
                {
                    _selectedMaterialId = captured.Id;
                    RefreshProperties();
                }));
        }

        _materialNameBox.Text = SelectedMaterial?.Name ?? "";
        _materialNameBox.IsEnabled = SelectedMaterial != null;
        _materialSwatch.Background = SelectedMaterial is { } selected
            ? MaterialBrush(selected)
            : Brush(80, 80, 80);

        _slotList.Children.Clear();
        if (obj == null)
        {
            _slotList.Children.Add(new TextBlock
                { Text = "(未選択)", FontSize = 12 });
            return;
        }
        _selectedSlotIndex = Math.Clamp(_selectedSlotIndex, 0,
            Math.Max(0, obj.MaterialSlots.Count - 1));
        for (var i = 0; i < obj.MaterialSlots.Count; i++)
        {
            var material = _scene.SlotMaterial(obj, i);
            var slot = i;
            var faceCount = obj.Faces
                .Select((_, faceIndex) => obj.FaceSlot(faceIndex))
                .Count(s => s == slot);
            _slotList.Children.Add(MaterialRow(material,
                $"{slot}: {material.Name} ({faceCount}面)",
                slot == _selectedSlotIndex,
                () =>
                {
                    _selectedSlotIndex = slot;
                    _selectedMaterialId = material.Id;
                    RefreshProperties();
                }));
        }
    }

    /// <summary>
    /// When the face selection changes, select the material slot assigned
    /// to the selected face(s) in the slot list (and library). Manual slot
    /// clicks are not overridden until the face selection changes again.
    /// </summary>
    private void SyncSlotSelectionToFaceSelection(MeshObject? obj)
    {
        var key = obj == null || _mode != ComponentMode.Face ||
                  _selectedFaces.Count == 0
            ? ""
            : $"{obj.Id}:{string.Join(",", _selectedFaces.OrderBy(i => i))}";
        if (key == _lastFaceSelectionKey) return;
        _lastFaceSelectionKey = key;
        if (key.Length == 0 || obj == null) return;
        var face = _selectedFaces.Min();
        if (face < 0 || face >= obj.Faces.Count) return;
        _selectedSlotIndex = obj.FaceSlot(face);
        if (_selectedSlotIndex < obj.MaterialSlots.Count)
            _selectedMaterialId = obj.MaterialSlots[_selectedSlotIndex];
    }

    private void CreateMaterialFromPanel()
    {
        Execute(() =>
        {
            var material = _scene.CreateMaterial();
            _selectedMaterialId = material.Id;
            if (ActiveObject is { Locked: false } obj)
            {
                obj.MaterialSlots.Add(material.Id);
                _selectedSlotIndex = obj.MaterialSlots.Count - 1;
            }
        });
        UpdateStatus($"マテリアルを作成しました: {SelectedMaterial?.Name}");
    }

    private void DuplicateSelectedMaterial()
    {
        if (SelectedMaterial is not { } source) return;
        Execute(() =>
        {
            var copy = _scene.CreateMaterial(source.Name,
                source.R, source.G, source.B);
            _selectedMaterialId = copy.Id;
        });
    }

    private void DeleteSelectedMaterial()
    {
        if (SelectedMaterial is not { } material) return;
        Execute(() =>
        {
            _scene.Materials.Remove(material);
            _selectedMaterialId = _scene.Materials.FirstOrDefault()?.Id;
            _scene.EnsureMaterials();
        });
        UpdateStatus($"マテリアルを削除しました: {material.Name}");
    }

    private void RenameSelectedMaterial()
    {
        if (_refreshingPanel || SelectedMaterial is not { } material) return;
        var name = _materialNameBox.Text.Trim();
        if (name.Length == 0 || name == material.Name) return;
        Execute(() => material.Name = _scene.UniqueMaterialName(name));
    }

    private void AddSelectedMaterialAsSlot()
    {
        if (ActiveObject is not { } obj || obj.Locked ||
            SelectedMaterial is not { } material)
        {
            UpdateStatus("オブジェクトとマテリアルを選択してください");
            return;
        }
        Execute(() =>
        {
            obj.MaterialSlots.Add(material.Id);
            _selectedSlotIndex = obj.MaterialSlots.Count - 1;
        });
    }

    private void RemoveSelectedSlot()
    {
        if (ActiveObject is not { } obj || obj.Locked ||
            obj.MaterialSlots.Count <= 1)
        {
            UpdateStatus("最後のスロットは削除できません");
            return;
        }
        var removed = _selectedSlotIndex;
        Execute(() =>
        {
            obj.MaterialSlots.RemoveAt(removed);
            for (var i = 0; i < obj.FaceMaterialSlots.Count; i++)
            {
                if (obj.FaceMaterialSlots[i] == removed)
                    obj.FaceMaterialSlots[i] = 0;
                else if (obj.FaceMaterialSlots[i] > removed)
                    obj.FaceMaterialSlots[i]--;
            }
            _selectedSlotIndex = Math.Max(0, removed - 1);
            _scene.EnsureMaterials();
        });
    }

    /// <summary>Finds (or adds) the slot holding the selected material.</summary>
    private int EnsureSlotForSelectedMaterial(MeshObject obj)
    {
        var material = SelectedMaterial!;
        var slot = obj.MaterialSlots.IndexOf(material.Id);
        if (slot < 0)
        {
            obj.MaterialSlots.Add(material.Id);
            slot = obj.MaterialSlots.Count - 1;
        }
        _selectedSlotIndex = slot;
        return slot;
    }

    private void AssignMaterialToObject()
    {
        if (ActiveObject is not { } obj || obj.Locked ||
            SelectedMaterial is not { } material)
        {
            UpdateStatus("オブジェクトとマテリアルを選択してください");
            return;
        }
        Execute(() =>
        {
            var slot = EnsureSlotForSelectedMaterial(obj);
            obj.AssignSlotToFaces(slot,
                Enumerable.Range(0, obj.Faces.Count));
            _scene.EnsureMaterials();
        });
        UpdateStatus($"{obj.Name} 全体へ {material.Name} を割り当てました");
    }

    private void AssignMaterialToSelectedFaces()
    {
        if (ActiveObject is not { } obj || obj.Locked ||
            SelectedMaterial is not { } material)
        {
            UpdateStatus("オブジェクトとマテリアルを選択してください");
            return;
        }
        if (_mode != ComponentMode.Face || _selectedFaces.Count == 0)
        {
            UpdateStatus("フェースモード (F11) でフェースを選択してください");
            return;
        }
        var faces = _selectedFaces.ToList();
        Execute(() =>
        {
            var slot = EnsureSlotForSelectedMaterial(obj);
            obj.AssignSlotToFaces(slot, faces);
            _scene.EnsureMaterials();
        });
        UpdateStatus($"{faces.Count}面へ {material.Name} を割り当てました");
    }
}
