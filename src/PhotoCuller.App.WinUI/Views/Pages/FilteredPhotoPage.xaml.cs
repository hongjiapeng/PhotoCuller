using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoCuller.App.WinUI.ViewModels;
using PhotoCuller.Core.Enums;
using Microsoft.Extensions.DependencyInjection;
using PhotoCuller.Core.Interfaces.Platform;
using PhotoCuller.Infrastructure.Export;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PhotoCuller.App.WinUI.Views.Pages;

/// <summary>
/// Reusable filtered photo grid.
/// Navigated-to with a FilterMode parameter to show keep/review/trash photos.
/// </summary>
public sealed partial class FilteredPhotoPage : Page
{
    public enum FilterMode { Keep, Review, Trash, Picks }

    private bool _busy;

    private MainViewModel? _vm;
    private FilterMode _mode = FilterMode.Keep;
    private string _search = string.Empty;
    private bool _isSubscribed;

    public FilteredPhotoPage()
    {
        InitializeComponent();
        Unloaded += (_, _) => DetachViewModel();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _vm = App.Services.GetService(typeof(MainViewModel)) as MainViewModel;
        if (_vm is null) return;

        if (e.Parameter is FilterMode m) _mode = m;

        ConfigurePage();
        AttachViewModel();

        if (_vm.AllPhotos.Count == 0)
            await _vm.LoadFromDatabaseAsync();

        ApplyFilter();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        DetachViewModel();
    }

    private void AttachViewModel()
    {
        if (_vm is null || _isSubscribed)
            return;

        _vm.PropertyChanged += Vm_PropertyChanged;
        _vm.AllPhotos.CollectionChanged += AllPhotos_CollectionChanged;
        _isSubscribed = true;
    }

    private void DetachViewModel()
    {
        if (_vm is null || !_isSubscribed)
            return;

        _vm.PropertyChanged -= Vm_PropertyChanged;
        _vm.AllPhotos.CollectionChanged -= AllPhotos_CollectionChanged;
        _isSubscribed = false;
    }

    private void Vm_PropertyChanged(object? sender,
        System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.AllPhotos)
                           or nameof(MainViewModel.KeepCount)
                           or nameof(MainViewModel.PickCount)
                           or nameof(MainViewModel.IsDeleting)
                           or nameof(MainViewModel.IsScanning)
                           or nameof(MainViewModel.PendingCount)
                           or nameof(MainViewModel.TrashPhotos)
                           or nameof(MainViewModel.TrashCount))
            DispatcherQueue.TryEnqueue(ApplyFilter);
    }

    private bool _refreshQueued;

    private void AllPhotos_CollectionChanged(object? sender,
        System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _refreshQueued = false;
            ApplyFilter();
        });
    }

    private void ConfigurePage()
    {
        switch (_mode)
        {
            case FilterMode.Picks:
                PageTitle.Text = "我的精选";
                EmptyIcon.Glyph = "\uE735";
                EmptyText.Text = "暂无精选照片";
                EmptyHint.Text = "点击照片详情中的「加入我的精选」，再回到这里查看或导出";
                BatchBtn.Visibility = Visibility.Collapsed;
                PickActions.Visibility = Visibility.Visible;
                break;
            case FilterMode.Keep:
                PageTitle.Text   = "建议保留";
                EmptyIcon.Glyph  = "";
                EmptyText.Text   = "暂无推荐保留的照片";
                EmptyHint.Text   = "手动保留的照片会移到「我的精选」";
                BatchBtn.Content = "全部标记为待确认";
                break;
            case FilterMode.Review:
                PageTitle.Text   = "待确认";
                EmptyIcon.Glyph  = "";
                EmptyText.Text   = "暂无待处理照片";
                EmptyHint.Text   = "需要人工判断的照片会汇总到这里";
                BatchBtn.Content = "全部标记待删除";
                break;
            case FilterMode.Trash:
                PageTitle.Text   = "待删除";
                EmptyIcon.Glyph  = "";
                EmptyText.Text   = "暂无待删除照片";
                EmptyHint.Text   = "已标记待删除的照片会在这里做最后检查";
                BatchBtn.Visibility = Visibility.Collapsed;
                TrashActions.Visibility = Visibility.Visible;
                break;
        }
    }

    private void ApplyFilter()
    {
        if (_vm is null || !_isSubscribed) return;

        IEnumerable<PhotoItemViewModel> source = _mode switch
        {
            FilterMode.Keep   => _vm.KeepPhotos,
            FilterMode.Picks  => _vm.AllPhotos.Where(p => p.IsPicked),
            FilterMode.Review => _vm.AllPhotos.Where(p =>
                p.Status == RecommendationStatus.Review),
            FilterMode.Trash  => _vm.TrashPhotos,
            _                 => _vm.AllPhotos,
        };

        if (!string.IsNullOrEmpty(_search))
            source = source.Where(p =>
                p.FileName.Contains(_search, StringComparison.OrdinalIgnoreCase));

        var list = source.OrderByDescending(p => p.OverallScore ?? 0).ToList();

        PhotoGrid.ItemsSource = list;

        bool empty = list.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible  : Visibility.Collapsed;
        PhotoGrid.Visibility  = empty ? Visibility.Collapsed : Visibility.Visible;

        CountLabel.Text = $"({list.Count})";
        StatusBar.Text  = $"共 {list.Count} 张照片";
        BatchBtn.IsEnabled = list.Count > 0;
        if (_mode == FilterMode.Trash)
        {
            var available = !_busy && !_vm.IsScanning && !_vm.IsDeleting;
            PhotoGrid.IsEnabled = SearchBox.IsEnabled = !_busy && !_vm.IsDeleting;
            MoveTrashBtn.IsEnabled = available && _vm.TrashPhotos.Any(p => !p.IsMovedToTrash);
            DeleteBatchBtn.IsEnabled = available && !empty;
            DeleteBatchBtn.Content = _search.Length == 0
                ? $"彻底删除全部（{list.Count}）"
                : $"彻底删除搜索结果（{list.Count}）";
            EmptyText.Text = _search.Length == 0 ? "暂无待删除照片" : "没有匹配的待删除照片";
            EmptyHint.Text = _search.Length == 0 ? "已标记待删除的照片会在这里做最后检查" : "请调整搜索条件";
            StatusBar.Text = "标记不会移动文件。可改为待确认或精选，已移动的照片需先撤销移动。彻底删除无法撤销。";
        }
        if (_mode == FilterMode.Picks)
        {
            if (_vm.SelectedPhoto is null || !list.Contains(_vm.SelectedPhoto))
                _vm.SelectedPhoto = list.FirstOrDefault();
            PhotoGrid.SelectedItem = _vm.SelectedPhoto;
            foreach (var button in PickActions.Children.OfType<Button>())
                button.IsEnabled = !empty && !_busy && !_vm.IsScanning;
            ExportButton.Content = $"导出原片（{list.Count}）";
            StatusBar.Text = $"操作范围为当前结果（{list.Count} 张）。扫描其他目录前，请先保存清单或导出原片。";
            EmptyState.Visibility = empty && _search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (empty && _search.Length > 0) StatusBar.Text = "没有匹配的精选照片，请调整搜索条件。";
        }
    }

    private async void PickAction_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _vm is not { IsScanning: false } || sender is not Button { Tag: string action })
            return;

        var paths = PhotoGrid.Items.OfType<PhotoItemViewModel>().Where(p => p.IsPicked)
            .Select(p => p.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0) return;

        var dialogs = App.Services.GetRequiredService<IFileDialogService>();
        var notices = App.Services.GetRequiredService<INotificationService>();
        _busy = true;
        foreach (var button in PickActions.Children.OfType<Button>()) button.IsEnabled = false;
        try
        {
            switch (action)
            {
                case "list":
                    var file = await dialogs.PickSaveFileAsync("我的精选", ".txt");
                    if (string.IsNullOrEmpty(file)) return;
                    if (!file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("请保存为 .txt 文件");
                    await File.WriteAllLinesAsync(file, paths);
                    notices.ShowSuccess($"已保存 {paths.Length} 张原片的路径");
                    break;
                case "copy":
                    var files = new List<IStorageItem>();
                    foreach (var path in paths)
                        files.Add(await StorageFile.GetFileFromPathAsync(path));
                    var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
                    data.SetStorageItems(files);
                    Clipboard.SetContent(data);
                    Clipboard.Flush();
                    notices.ShowSuccess($"已复制 {files.Count} 张原片，可在资源管理器中粘贴");
                    break;
                case "export":
                    var folder = await dialogs.PickFolderAsync();
                    if (string.IsNullOrEmpty(folder)) return;
                    var progress = new Progress<int>(n =>
                    {
                        if (_busy) StatusBar.Text = $"正在导出 {n} / {paths.Length}";
                    });
                    var result = await Task.Run(() => OriginalPhotoExporter.Copy(paths, folder, progress));
                    var summary = $"已导出 {result.Copied} 张，重命名 {result.Renamed} 张，跳过 {result.Errors.Count} 张";
                    if (!IsLoaded)
                    {
                        notices.ShowWarning(summary);
                        return;
                    }
                    var dialog = new ContentDialog
                    {
                        XamlRoot = XamlRoot,
                        Title = "导出结果",
                        Content = string.Join("\n", new[] { summary, folder }.Concat(result.Errors.Take(3))),
                        PrimaryButtonText = "打开文件夹",
                        CloseButtonText = "关闭"
                    };
                    if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                        await Windows.System.Launcher.LaunchFolderPathAsync(folder);
                    break;
            }
        }
        catch (Exception ex)
        {
            notices.ShowError($"精选照片操作失败：{ex.Message}");
        }
        finally
        {
            _busy = false;
            if (IsLoaded) ApplyFilter();
        }
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        _search = sender.Text.Trim();
        ApplyFilter();
    }

    private void PhotoGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PhotoItemViewModel vm && _vm is not null)
            _vm.SelectedPhoto = vm;
    }

    private PhotoItemViewModel? GetPhotoFromSender(object sender)
    {
        if (sender is not FrameworkElement { Tag: Guid id } || _vm is null)
            return null;

        return _vm.AllPhotos.FirstOrDefault(p => p.Id == id);
    }

    private async void MarkKeep_Click(object sender, RoutedEventArgs e)
    {
        var photo = GetPhotoFromSender(sender);
        if (photo is null || _vm is null) return;

        await _vm.MarkKeepCommand.ExecuteAsync(photo);
        _vm.SelectedPhoto = photo;
        ApplyFilter();
    }

    private async void MarkReview_Click(object sender, RoutedEventArgs e)
    {
        var photo = GetPhotoFromSender(sender);
        if (photo is null || _vm is null) return;

        await _vm.MarkReviewCommand.ExecuteAsync(photo);
        _vm.SelectedPhoto = photo;
        ApplyFilter();
    }

    private async void DeleteBatch_Click(object sender, RoutedEventArgs e)
    {
        if (_mode != FilterMode.Trash || _busy || _vm is not { IsScanning: false, IsDeleting: false })
            return;

        var photos = PhotoGrid.Items.OfType<PhotoItemViewModel>().ToArray();
        if (photos.Length == 0 || photos.Any(p => !p.IsPendingDeletion)) return;

        var scope = _search.Length == 0 ? "全部待删除照片" : $"文件名包含「{_search}」的搜索结果";
        var moved = photos.Count(p => p.IsMovedToTrash);
        var notices = App.Services.GetRequiredService<INotificationService>();
        _busy = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = $"彻底删除 {photos.Length} 张照片？",
                Content = $"范围：{scope}。\n原位置 {photos.Length - moved} 张，待删除目录 {moved} 张。\n\n文件将从磁盘永久删除，不经过回收站，无法撤销。",
                PrimaryButtonText = $"彻底删除 {photos.Length} 张",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !IsLoaded) return;

            ApplyFilter();
            StatusBar.Text = $"正在彻底删除 0 / {photos.Length}";
            var progress = new Progress<int>(n =>
            {
                if (_busy && IsLoaded) StatusBar.Text = $"正在彻底删除 {n} / {photos.Length}";
            });
            var errors = await _vm.DeleteBatchPermanentlyAsync(photos, progress);
            var summary = $"已彻底删除 {photos.Length - errors.Count} 张照片";
            if (errors.Count == 0)
            {
                notices.ShowSuccess(summary);
                return;
            }

            summary += $"，失败 {errors.Count} 张";
            if (!IsLoaded)
            {
                notices.ShowWarning(summary);
                return;
            }
            await new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = summary,
                Content = new ScrollViewer
                {
                    MaxHeight = 320,
                    Content = new TextBlock
                    {
                        Text = string.Join("\n\n", errors),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                    },
                },
                CloseButtonText = "关闭",
            }.ShowAsync();
        }
        catch (Exception ex)
        {
            notices.ShowError(ex.Message);
        }
        finally
        {
            _busy = false;
            if (IsLoaded) ApplyFilter();
        }
    }

    private async void PermanentDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_mode != FilterMode.Trash || _busy || _vm is not { IsScanning: false, IsDeleting: false }
            || GetPhotoFromSender(sender) is not { IsPendingDeletion: true } photo) return;

        _busy = true;
        try
        {
            var path = await _vm.GetDeletionTargetAsync(photo.Id);
            if (!IsLoaded) return;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "彻底删除这张照片？",
                Content = new TextBlock
                {
                    Text = $"{path}\n\n将从磁盘永久删除这一个文件，不经过回收站，无法撤销。",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "彻底删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await _vm.DeletePermanentlyAsync(photo, path);
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<INotificationService>().ShowError(ex.Message);
        }
        finally
        {
            _busy = false;
            ApplyFilter();
        }
    }

    private async void MarkDelete_Click(object sender, RoutedEventArgs e)
    {
        var photo = GetPhotoFromSender(sender);
        if (photo is null || _vm is null) return;

        await _vm.MarkDeleteCommand.ExecuteAsync(photo);
        _vm.SelectedPhoto = photo;
        ApplyFilter();
    }

    private async void BatchBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;

        switch (_mode)
        {
            case FilterMode.Review:
            {
                var reviewPhotos = _vm.AllPhotos
                    .Where(p => p.Status == RecommendationStatus.Review)
                    .ToList();
                if (reviewPhotos.Count == 0) return;

                var dialog = new ContentDialog
                {
                    Title             = "标记待删除",
                    Content           = $"将把 {reviewPhotos.Count} 张待确认照片标记为待删除。\n稍后可在“待删除”页最终移动到待删除目录。",
                    PrimaryButtonText = "继续",
                    CloseButtonText   = "取消",
                    DefaultButton     = ContentDialogButton.Close,
                    XamlRoot          = XamlRoot,
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    foreach (var vm in reviewPhotos)
                        await _vm.MarkDeleteCommand.ExecuteAsync(vm);
                    ApplyFilter();
                }
                break;
            }
            case FilterMode.Trash:
                await _vm.MoveMarkedToTrashCommand.ExecuteAsync(null);
                ApplyFilter();
                break;
            case FilterMode.Keep:
            {
                var keepPhotos = _vm.KeepPhotos.ToList();
                foreach (var vm in keepPhotos)
                    await _vm.MarkReviewCommand.ExecuteAsync(vm);
                ApplyFilter();
                break;
            }
        }
    }
}
