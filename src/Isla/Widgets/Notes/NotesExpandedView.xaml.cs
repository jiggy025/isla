using System.Windows.Controls;
using System.Windows.Threading;

namespace Isla.Widgets.Notes;

public partial class NotesExpandedView : UserControl
{
    public NotesExpandedView()
    {
        InitializeComponent();

        // Opening the Notes page puts the cursor in the text, ready to type.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    Editor.Focus();
                    Editor.CaretIndex = Editor.Text.Length;
                });
            }
        };
    }
}
