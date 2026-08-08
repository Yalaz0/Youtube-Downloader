using System.Windows.Controls;

namespace FastLoad.App.Controls;

public partial class QueueItemCard : UserControl
{
    public QueueItemCard()
    {
        InitializeComponent();
        Loaded += async (_, _) => { if (DataContext is ViewModels.QueueItemViewModel item) await item.EnsureThumbnailAsync(); };
        Unloaded += (_, _) => { if (DataContext is ViewModels.QueueItemViewModel item) item.CancelThumbnailLoad(); };
    }
}
