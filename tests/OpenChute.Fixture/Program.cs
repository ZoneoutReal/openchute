using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenChute.Fixture;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        var stack = new StackPanel { Margin = new Thickness(24) };
        var window = new Window
        {
            Title = "OpenChute QA Fixture",
            Width = 450,
            Height = 440,
            Background = Brushes.White,
            FontSize = 16,
            Content = stack
        };

        var result = new TextBlock { Text = "Count: 0", Margin = new Thickness(0, 8, 0, 12) };
        int count = 0;
        Button CreateCounter()
        {
            var counter = new Button { Content = "Increment", Padding = new Thickness(12, 6, 12, 6) };
            AutomationProperties.SetAutomationId(counter, "increment");
            counter.Click += (_, _) => result.Text = $"Count: {++count}";
            return counter;
        }

        var holder = new ContentControl { Content = CreateCounter() };
        stack.Children.Add(holder);
        stack.Children.Add(result);
        stack.Children.Add(new TextBlock { Text = "Test notes" });
        var notes = new TextBox
        {
            Text = "Existing text",
            AcceptsReturn = true,
            MinHeight = 95,
            Margin = new Thickness(0, 0, 0, 10)
        };
        AutomationProperties.SetName(notes, "Test notes");
        AutomationProperties.SetAutomationId(notes, "notes");
        stack.Children.Add(notes);

        stack.Children.Add(new TextBlock { Text = "Password field (synthetic)" });
        var password = new PasswordBox { Margin = new Thickness(0, 0, 0, 12) };
        AutomationProperties.SetName(password, "Test password");
        stack.Children.Add(password);

        var replace = new Button { Content = "Replace Increment control", Margin = new Thickness(0, 0, 0, 6) };
        replace.Click += (_, _) => holder.Content = CreateCounter();
        stack.Children.Add(replace);

        var modal = new Button { Content = "Show a dialog" };
        modal.Click += (_, _) => MessageBox.Show(window, "Synthetic dialog", "OpenChute QA Fixture");
        stack.Children.Add(modal);
        new Application().Run(window);
    }
}
