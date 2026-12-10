
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RandomVideoDistributor.Models;
using RandomVideoDistributor.Services;
using RandomVideoDistributor.Views;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RandomVideoDistributor.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private VideoFileItem[] _scannedVideos = [];
    private readonly VideoExtensionSettingsService _settingsService = new();
    private readonly VideoReportService _reportService = new();

    private VideoExtensionSettings _extensionSettings = new();

    [ObservableProperty]
    public partial string? SourceFolder { get; set; }

    [ObservableProperty]
    public partial string? OutputFolder { get; set; }

    [ObservableProperty]
    public partial decimal? VideosPerFolder { get; set; } = 5;

    [ObservableProperty]
    public partial int VideoCount { get; set; }

    [ObservableProperty]
    public partial int OutputFolderCount { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; }
        = "لم يتم فحص أي مجلد حتى الآن.";

    public MainViewModel()
        : this(new VideoExtensionSettingsService().Load())
    {
    }

    public MainViewModel(VideoExtensionSettings extensionSettings)
    {
        _extensionSettings = extensionSettings;
    }

    [RelayCommand]
    private async Task ChooseSourceFolder()
    {
        var folder = await PickFolderAsync("اختر مجلد الفيديوهات المصدر");

        if (folder is not null)
        {
            SourceFolder = folder;
            StatusMessage = "تم اختيار مجلد المصدر. اضغط فحص الفيديوهات.";
        }
    }

    [RelayCommand]
    private async Task ChooseOutputFolder()
    {
        var folder = await PickFolderAsync("اختر مكان حفظ النتائج");

        if (folder is not null)
        {
            OutputFolder = folder;
        }
    }

    private static async Task<string?> PickFolderAsync(string title)
    {
        var window =
            (App.Current?.ApplicationLifetime
                as Avalonia.Controls.ApplicationLifetimes
                    .IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        var topLevel = TopLevel.GetTopLevel(window);

        if (topLevel?.StorageProvider is not { } storageProvider)
        {
            return null;
        }

        var folders = await storageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false
            });

        return folders.Count > 0
            ? folders[0].TryGetLocalPath()
            : null;
    }

    [RelayCommand]
    private async Task ScanVideos()
    {
        if (string.IsNullOrWhiteSpace(SourceFolder) ||
            !Directory.Exists(SourceFolder))
        {
            StatusMessage = "من فضلك اختر مجلد مصدر صالحًا.";
            return;
        }

        _extensionSettings = _settingsService.Load();

        StatusMessage = "جارٍ فحص الفيديوهات...";
        VideoCount = 0;
        OutputFolderCount = 0;

        try
        {
            var files = await Task.Run(() =>
                Directory.EnumerateFiles(
                    SourceFolder,
                    "*",
                    SearchOption.AllDirectories)
                .Where(file =>
                    _extensionSettings.Extensions.Contains(
                        Path.GetExtension(file).TrimStart('.'),
                        StringComparer.OrdinalIgnoreCase))
                .Select(file => new VideoFileItem
                {
                    FullPath = file,
                    CreationTime = File.GetCreationTime(file)
                })
                .ToArray());

            _scannedVideos = files;
            VideoCount = files.Length;

            OutputFolderCount = VideoCount == 0 ||
                                VideosPerFolder is null ||
                                VideosPerFolder < 1
                ? 0
                : (int)Math.Ceiling(
                    VideoCount / VideosPerFolder.Value);

            StatusMessage = VideoCount == 0
                ? "اكتمل الفحص، ولم يتم العثور على فيديوهات مدعومة."
                : "اكتمل الفحص بنجاح.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذر إكمال الفحص: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DistributeVideos()
    {
        if (string.IsNullOrWhiteSpace(SourceFolder) ||
            !Directory.Exists(SourceFolder))
        {
            StatusMessage = "من فضلك اختر مجلد مصدر صالحًا.";
            return;
        }

        if (string.IsNullOrWhiteSpace(OutputFolder) ||
            !Directory.Exists(OutputFolder))
        {
            StatusMessage = "من فضلك اختر مجلد إخراج صالحًا.";
            return;
        }

        if (VideosPerFolder is null ||
            VideosPerFolder < 1 ||
            VideosPerFolder != decimal.Truncate(VideosPerFolder.Value))
        {
            StatusMessage = "أدخل عددًا صحيحًا أكبر من صفر.";
            return;
        }

        if (_scannedVideos.Length == 0)
        {
            StatusMessage = "افحص الفيديوهات أولًا قبل بدء التوزيع.";
            return;
        }

        string sourcePath = Path.GetFullPath(SourceFolder);
        string outputPath = Path.GetFullPath(OutputFolder);

        string relativePath = Path.GetRelativePath(
            sourcePath,
            outputPath);

        if (relativePath == "." ||
            (!Path.IsPathRooted(relativePath) &&
             relativePath != ".." &&
             !relativePath.StartsWith(
                 $"..{Path.DirectorySeparatorChar}",
                 StringComparison.Ordinal)))
        {
            StatusMessage = "اختر مجلد إخراج خارج مجلد المصدر.";
            return;
        }

        ProgressWindow? progressWindow = null;
        bool allowProgressWindowClose = false;

        using var cancellationTokenSource =
            new CancellationTokenSource();

        CancellationToken cancellationToken =
            cancellationTokenSource.Token;

        var progressViewModel = new ProgressViewModel
        {
            TotalVideos = _scannedVideos.Length,
            IsPreparing = true,
            IsCopying = false,
            IsCancelling = false,
            StatusMessage = "جارٍ تجهيز الملفات للنسخ والتوزيع..."
        };

        try
        {
            StatusMessage = "جارٍ تجهيز عملية التوزيع...";

            // عرض نافذة التقدم قبل بدء أي عمليات حسابية.
            progressWindow = new ProgressWindow(progressViewModel);

            // استقبال طلب الإلغاء من زر النافذة.
            progressWindow.CancelRequested += (_, _) =>
            {
                cancellationTokenSource.Cancel();
            };

            // منع إغلاق النافذة أثناء تنفيذ العملية.
            // الضغط على X أو Alt + F4 يطلب إلغاء العملية بدلًا من إغلاق النافذة.
            progressWindow.Closing += (_, eventArgs) =>
            {
                if (allowProgressWindowClose)
                {
                    return;
                }

                eventArgs.Cancel = true;

                if (!cancellationToken.IsCancellationRequested)
                {
                    progressViewModel.IsCancelling = true;
                    progressViewModel.StatusMessage = "جارٍ إلغاء العملية...";

                    cancellationTokenSource.Cancel();
                }
            };

            var progressOwnerWindow =
                (App.Current?.ApplicationLifetime
                    as Avalonia.Controls.ApplicationLifetimes
                        .IClassicDesktopStyleApplicationLifetime)?.MainWindow;

            if (progressOwnerWindow is not null)
            {
                progressWindow.Show(progressOwnerWindow);
            }
            else
            {
                progressWindow.Show();
            }
            // إتاحة الفرصة للواجهة لرسم النافذة قبل بدء التجهيز.
            await Task.Delay(100);

            cancellationToken.ThrowIfCancellationRequested();

            // حساب إجمالي أحجام الملفات في الخلفية مع دعم الإلغاء.
            long totalBytes = await Task.Run(() =>
            {
                long total = 0;

                foreach (var video in _scannedVideos)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    total += new FileInfo(video.FullPath).Length;
                }

                return total;
            }, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            progressViewModel.InitializeProgress(totalBytes);

            // استقبال تحديثات النسخ.
            var progress = new Progress<VideoCopyRecord>(record =>
            {
                progressViewModel.UpdateCurrentFile(record);

                if (record.IsCompleted)
                {
                    progressViewModel.ProcessedVideos++;

                    if (record.IsSuccessful)
                    {
                        progressViewModel.SuccessfulCopies++;
                    }
                    else
                    {
                        progressViewModel.FailedCopies++;
                    }
                }
            });

            // استقبال تحديثات مرحلة التجهيز.
            var preparationProgress = new Progress<string>(message =>
            {
                const string copyingStartedMessage =
                    "اكتمل تجهيز المجموعات، جارٍ بدء نسخ الفيديوهات...";

                if (message == copyingStartedMessage)
                {
                    progressViewModel.StartCopying();
                }
                else
                {
                    progressViewModel.UpdatePreparationStatus(message);
                }
            });

            StatusMessage = "جارٍ تجهيز مجموعات التوزيع...";

            // تنفيذ عملية التوزيع في الخلفية مع تمرير آلية الإلغاء.
            var result = await Task.Run(() =>
                VideoDistributionService.Distribute(
                    _scannedVideos,
                    (int)VideosPerFolder.Value,
                    outputPath,
                    progress,
                    preparationProgress,
                    cancellationToken),
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            // انتهت عملية التوزيع؛ يمكن إغلاق نافذة التقدم الآن.
            allowProgressWindowClose = true;
            progressWindow.Close();
            progressWindow = null;

            StatusMessage = "اكتمل النسخ، جارٍ حفظ التقرير...";

            // حفظ التقرير بعد اكتمال التوزيع بنجاح فقط.
            string reportPath = await Task.Run(() =>
                _reportService.SaveCsvReport(result));

            StatusMessage =
                $"اكتملت العملية. إجمالي الفيديوهات: {result.TotalVideos}، " +
                $"نجح النسخ: {result.SuccessfulCopies}، " +
                $"فشل النسخ: {result.FailedCopies}، " +
                $"عدد المجلدات: {result.CreatedFolderCount}.\n" +
                $"تم حفظ التقرير في: {reportPath}";

            // تجهيز نافذة التقرير.
            var reportViewModel =
                new DistributionReportViewModel(result, reportPath);

            var reportWindow =
                new DistributionReportWindow(reportViewModel);

            // الحصول على النافذة الرئيسية لتكون مالك نافذة التقرير.
            var mainWindow =
                (App.Current?.ApplicationLifetime
                    as Avalonia.Controls.ApplicationLifetimes
                        .IClassicDesktopStyleApplicationLifetime)?.MainWindow;

            if (mainWindow is not null)
            {
                await reportWindow.ShowDialog(mainWindow);
            }
            else
            {
                reportWindow.Show();
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "تم إلغاء عملية التوزيع.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذر إكمال التوزيع: {ex.Message}";
        }
        finally
        {
            // السماح بالإغلاق البرمجي بعد انتهاء العملية أو إلغائها.
            allowProgressWindowClose = true;

            progressWindow?.Close();
            progressWindow = null;
        }
    }
}
