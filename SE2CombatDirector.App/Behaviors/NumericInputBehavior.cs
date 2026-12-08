using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace SE2CombatDirector.App.Behaviors;

/// <summary>
/// Declarative WPF attached behaviors for numeric <see cref="TextBox"/> inputs:
/// commits bindings on <see cref="Key.Enter"/>, reverts on <see cref="Key.Escape"/>,
/// and optionally selects all text when focusing via mouse click.
/// </summary>
public static class NumericInputBehavior
{
    public static readonly DependencyProperty CommitOnEnterAndEscapeProperty =
        DependencyProperty.RegisterAttached(
            "CommitOnEnterAndEscape",
            typeof(bool),
            typeof(NumericInputBehavior),
            new PropertyMetadata(false, OnCommitOnEnterAndEscapeChanged));

    public static readonly DependencyProperty SelectAllOnMouseFocusProperty =
        DependencyProperty.RegisterAttached(
            "SelectAllOnMouseFocus",
            typeof(bool),
            typeof(NumericInputBehavior),
            new PropertyMetadata(false, OnSelectAllOnMouseFocusChanged));

    public static bool GetCommitOnEnterAndEscape(DependencyObject obj) =>
        (bool)obj.GetValue(CommitOnEnterAndEscapeProperty);

    public static void SetCommitOnEnterAndEscape(DependencyObject obj, bool value) =>
        obj.SetValue(CommitOnEnterAndEscapeProperty, value);

    public static bool GetSelectAllOnMouseFocus(DependencyObject obj) =>
        (bool)obj.GetValue(SelectAllOnMouseFocusProperty);

    public static void SetSelectAllOnMouseFocus(DependencyObject obj, bool value) =>
        obj.SetValue(SelectAllOnMouseFocusProperty, value);

    private static void OnCommitOnEnterAndEscapeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox textBox)
        {
            return;
        }

        if (e.NewValue is true)
        {
            textBox.PreviewKeyDown += OnTextBoxPreviewKeyDown;
        }
        else
        {
            textBox.PreviewKeyDown -= OnTextBoxPreviewKeyDown;
        }
    }

    private static void OnSelectAllOnMouseFocusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox textBox)
        {
            return;
        }

        if (e.NewValue is true)
        {
            textBox.GotKeyboardFocus += OnTextBoxGotKeyboardFocus;
            textBox.PreviewMouseLeftButtonDown += OnTextBoxPreviewMouseLeftButtonDown;
        }
        else
        {
            textBox.GotKeyboardFocus -= OnTextBoxGotKeyboardFocus;
            textBox.PreviewMouseLeftButtonDown -= OnTextBoxPreviewMouseLeftButtonDown;
        }
    }

    private static void OnTextBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox textBox)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            BindingOperations.GetBindingExpression(textBox, TextBox.TextProperty)?.UpdateSource();
            textBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            BindingOperations.GetBindingExpression(textBox, TextBox.TextProperty)?.UpdateTarget();
            textBox.SelectAll();
            e.Handled = true;
        }
    }

    private static void OnTextBoxGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            textBox.SelectAll();
        }
    }

    private static void OnTextBoxPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is TextBox textBox && !textBox.IsKeyboardFocusWithin)
        {
            textBox.Focus();
            e.Handled = true;
        }
    }
}
