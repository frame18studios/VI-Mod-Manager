using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;

namespace ViModManager.Views;

/// <summary>
/// Keyboard-accessible tab strip: Left/Right/Home/End move and select tabs, names are exposed to
/// screen readers, and the selection state is announced through ItemStatus.
/// </summary>
internal sealed class TabStrip
{
    private readonly List<Button> _buttons = new();
    private readonly Action<int>? _onSelect;

    public Border Root { get; }
    public int SelectedIndex { get; private set; }

    public TabStrip(IReadOnlyList<string> labels, int selected, Action<int>? onSelect = null, string name = "Pages")
    {
        _onSelect = onSelect;
        var row = new WrapPanel();
        for (int index = 0; index < labels.Count; index++)
        {
            int position = index;
            string label = labels[index];
            var button = new Button
            {
                Content = label,
                Margin = new Thickness(0, 0, 4, 0),
                IsTabStop = true,
            };
            button.Classes.Add("tab");
            ToolTip.SetTip(button, label);
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetControlTypeOverride(button, AutomationControlType.TabItem);
            AutomationProperties.SetHelpText(button,
                $"{name} tab {index + 1} of {labels.Count}. Use Left and Right arrow keys to switch.");
            button.Click += (_, _) => Select(position);
            button.KeyDown += (_, args) =>
            {
                if (_buttons.Count == 0)
                {
                    return;
                }

                int next = args.Key switch
                {
                    Key.Right => (SelectedIndex + 1) % _buttons.Count,
                    Key.Left => (SelectedIndex - 1 + _buttons.Count) % _buttons.Count,
                    Key.Home => 0,
                    Key.End => _buttons.Count - 1,
                    _ => -1,
                };
                if (next < 0)
                {
                    return;
                }

                args.Handled = true;
                Select(next);
                _buttons[next].Focus();
            };
            row.Children.Add(button);
            _buttons.Add(button);
        }

        Root = new Border
        {
            Child = row,
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(14),
            Background = Ui.Brush("SurfaceBrush"),
            BorderBrush = Ui.Brush("LineBrush"),
            BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetName(Root, name);
        AutomationProperties.SetControlTypeOverride(Root, AutomationControlType.Tab);
        Select(labels.Count == 0 ? 0 : Math.Clamp(selected, 0, labels.Count - 1), notify: false);
    }

    public void Select(int index, bool notify = true)
    {
        if (_buttons.Count == 0)
        {
            return;
        }

        SelectedIndex = Math.Clamp(index, 0, _buttons.Count - 1);
        for (int position = 0; position < _buttons.Count; position++)
        {
            bool active = position == SelectedIndex;
            _buttons[position].Classes.Set("selected", active);
            AutomationProperties.SetItemStatus(_buttons[position], active ? "Selected" : null);
        }

        if (notify)
        {
            _onSelect?.Invoke(SelectedIndex);
        }
    }
}
