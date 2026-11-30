using AccountabiliBuddy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace AccountabiliBuddy.App.Views;

/// <summary>
/// The goal detail pane's view (round 2 R5.3). It tells the heatmap the width of its own slot (never the window's), so the heatmap
/// crops weeks and steps its range down to fit (<see cref="GoalHeatmapViewModel.SetAvailableWidth"/>).
/// </summary>
public partial class GoalDetailView : UserControl
{
    public GoalDetailView()
    {
        InitializeComponent();
        HeatmapHost.SizeChanged += (_, e) => ReportHeatmapWidth(e.NewSize.Width);
        DataContextChanged += (_, _) => ReportHeatmapWidth(HeatmapHost.Bounds.Width);
    }

    /// <summary>The ⋮ next to Edit (the goal menu opens under it).</summary>
    public Control MenuAnchor => MenuButton;

    /// <summary>GS5: scrolls the Tasks card into view ("Open its tasks").</summary>
    public void ShowTasksCard() => TasksCard.BringIntoView();

    /// <summary>
    /// "Log a value…" / "Add time by hand…": scrolls today's day panel (its editor open) into view and puts the keyboard in its value box.
    /// The menu has just closed and given the focus back, so the box takes it after that.
    /// </summary>
    public void ShowDayEditor()
    {
        UpdateLayout();
        DayPanel.BringIntoView();
        // The spin box's own text box takes the keyboard (focusing the spin box itself leaves it on the box's frame), its number selected.
        TextBox? field = DayEditBox.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
        if (field is null)
        {
            DayEditBox.Focus();
            return;
        }

        field.Focus();
        field.SelectAll();
    }

    private void ReportHeatmapWidth(double width)
    {
        if (DataContext is GoalDetailViewModel detail && width > 0)
        {
            detail.Heatmap.SetAvailableWidth(width);
        }
    }
}
