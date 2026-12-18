using System.Windows;

namespace AutoRetargetter.App.Views;

public partial class ShortcutsWindow : Window
{
    public ShortcutsWindow()
    {
        InitializeComponent();
        List.ItemsSource = new List<KeyValuePair<string, string>>
        {
            new("Space", "Play / pause"),
            new("Left / Right", "Previous / next frame"),
            new("Home / End", "Go to start / end (of the export range)"),
            new("I / O", "Export start / end = current frame"),
            new("F", "Frame character in the viewport"),
            new("LMB click", "Select the bone under the cursor (click again: next overlapping bone)"),
            new("[ / ]", "Select parent / first child of the selected bone"),
            new("Drag a gizmo ring", "Rotate the selected bone (Ctrl: 5° steps, Esc: cancel)"),
            new("Timeline: drag a layer edge", "Trim that sequence item's start / end frame"),
            new("Timeline: Alt+drag a layer", "Slip: move the item's start and end together"),
            new("Timeline: drag a blue flag", "Move the export range (on the ruler)"),
            new("Drag a number left/right", "Change it (Shift ×10, Ctrl ×0.1); click to type, ↑/↓ nudge"),
            new("Ctrl+Z", "Undo (bone rotation, mapping, sequence, export/retarget options)"),
            new("Ctrl+Y / Ctrl+Shift+Z", "Redo"),
            new("LMB drag", "Orbit camera"),
            new("MMB / Shift+LMB drag", "Pan camera"),
            new("Wheel / RMB drag", "Zoom"),
            new("Ctrl+F", "Search source animations"),
            new("Ctrl+N", "New project"),
            new("Ctrl+O", "Open project"),
            new("Ctrl+S", "Save project"),
            new("Ctrl+Shift+S", "Save project as"),
            new("Ctrl+E", "Export animation"),
            new("F2 / double-click", "Edit a source bone in the mapping grid"),
            new("F1", "This dialog"),
        };
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
