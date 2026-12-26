using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Bwc.UI.List;

/// <summary>What the tree, the value list and the console list ask about keys, typed text and pressed elements.</summary>
internal static class ListInput
{
    public static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

    /// <summary>Either Shift key. The generic key and the side-specific keys are all checked.</summary>
    public static bool IsShiftDown() =>
        IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.LeftShift) || IsKeyDown(VirtualKey.RightShift);

    /// <summary>True for a type-ahead buffer such as "aaa", which cycles through the rows that start with it.</summary>
    public static bool IsRepeatedCharacter(string text) => text.All(character => character == text[0]);

    public static bool IsWithin(object? source, DependencyObject container)
    {
        for (var current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, container))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A press on a scroll bar of the list belongs to the bar.</summary>
    public static bool IsWithinScrollBar(object? source, DependencyObject list)
    {
        for (var current = source as DependencyObject;
            current is not null && !ReferenceEquals(current, list);
            current = VisualTreeHelper.GetParent(current))
        {
            if (current is ScrollBar)
            {
                return true;
            }
        }

        return false;
    }
}
