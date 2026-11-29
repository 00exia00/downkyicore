using System;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DownKyi.ViewModels;

namespace DownKyi.Views;

internal partial class ViewPublication : UserControl
{
    public ViewPublication()
    {
        InitializeComponent();
        NameMedias.ItemsView.CollectionChanged += OnMediaItemsChanged;
    }

    private void OnMediaItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (DataContext is not ViewPublicationViewModel { IsDynamicMode: true }
            || e.Action != NotifyCollectionChangedAction.Add
            || e.NewStartingIndex <= 0
            || e.NewItems is not [object firstNew, ..])
        {
            return;
        }

        NameMedias.LayoutUpdated += ShowFirstNewRow;

        void ShowFirstNewRow(object? layoutSender, EventArgs layoutArgs)
        {
            NameMedias.LayoutUpdated -= ShowFirstNewRow;
            if (NameMedias.ContainerFromItem(firstNew) is { } card && card.FindAncestorOfType<ScrollViewer>() is { } scroll)
            {
                // A viewport-high target brings the start of the new batch to the top when space permits.
                card.BringIntoView(new Rect(0, 0, card.Bounds.Width, scroll.Viewport.Height));
            }
        }
    }
}
