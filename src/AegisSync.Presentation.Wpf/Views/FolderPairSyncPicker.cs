using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

// Gives the compact folder-pair selector the same hover interaction as Review.
public sealed class FolderPairSyncPicker : ComboBox
{
    private HoverChoicePopup<FolderPairSyncPicker>? _hover;

    public override void OnApplyTemplate()
    {
        _hover?.Close();
        base.OnApplyTemplate();
        _hover = GetTemplateChild("PART_HoverPopup") is Popup popup &&
                 GetTemplateChild("PART_HoverChoices") is Panel choices
            ? new(popup, choices, BuildChoices)
            : null;
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        if (!IsDropDownOpen && e.LeftButton != MouseButtonState.Pressed)
            _hover?.EnterAnchor(this);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover?.LeaveAnchor(this);
    }

    protected override void OnDropDownOpened(EventArgs e)
    {
        _hover?.Close();
        base.OnDropDownOpened(e);
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        _hover?.Close();
        base.OnPreviewMouseWheel(e);
    }

    private static IReadOnlyList<Button> BuildChoices(FolderPairSyncPicker picker)
    {
        if (picker.IsDropDownOpen || picker.DataContext is not EditableFolderPair pair)
            return [];

        var style = (Style)picker.FindResource("SyncModeHoverItemStyle");
        return picker.Items.OfType<EditorChoiceOption>().Select(option =>
        {
            var button = new Button
            {
                Style = style,
                Content = option,
                ContentTemplate = picker.ItemTemplate
            };
            AutomationProperties.SetName(button, option.Label);
            button.Click += (_, _) =>
            {
                picker._hover?.Close();
                if (picker.IsEnabled && ReferenceEquals(picker.DataContext, pair))
                    picker.SetCurrentValue(SelectedValueProperty, option.Value);
            };
            return button;
        }).ToArray();
    }
}
