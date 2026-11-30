using System.Data.SQLite;
using System.IO;
using MangaBinder.Bindings;
using MangaBinder.Bindings.Extraction;
using MangaBinder.Bindings.Inspection;
using MangaBinder.Controls;
using MangaBinder.Converters;
using MangaBinder.Helpers;
using MangaBinder.Jobs;
using MangaBinder.Series;
using MangaBinder.Settings;
using MangaBinder.Tags;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using HalationGhost.Wpf.Ui.Shell;
using Wpf.Ui;

namespace MangaBinder.Extensions;

/// <summary>
/// <see cref="IServiceCollection"/> の拡張メソッドを提供します。
/// </summary>
public static class ServiceCollectionExtensions
{
	/// <summary>
	/// SQLite の接続文字列を生成し、関連サービスを DI 登録します。
	/// DB ファイルの物理的な初期化は <see cref="MangaBinderInitializer"/> が担います。
	/// </summary>
	/// <param name="services">DI サービスコレクション。</param>
	/// <param name="config">アプリケーション設定。</param>
	/// <returns>メソッドチェーン用に <paramref name="services"/> を返します。</returns>
	public static IServiceCollection AddMangaDb(this IServiceCollection services, IConfiguration config)
	{
		var relativePath = config["Database:RelativePath"]!;
		var dbPath = Path.Combine(AppContext.BaseDirectory, relativePath);

		var connectionString = new SQLiteConnectionStringBuilder
		{
			DataSource = dbPath,
			JournalMode = SQLiteJournalModeEnum.Wal,
			BusyTimeout = 5000,
		}.ToString();

		var appSettings = new AppSettings { ConnectionString = connectionString };
		services.AddSingleton(appSettings);
		services.AddSingleton<IMangaBinderConfig>(appSettings);
		services.AddScoped(sp => new SharedSettingsRepository(sp.GetRequiredService<AppSettings>().ConnectionString));
		services.AddScoped<JobRepository>();
		services.AddScoped<SettingsRepository>();
		services.AddScoped<SettingsManager>();
		services.AddScoped<MangaRepository>();
		services.AddScoped<WorkMangaSeriesRepository>();
		services.AddScoped<BindingQueueRepository>();

		return services;
	}

	/// <summary>
	/// ページ（View）を DI コンテナに登録します。
	/// </summary>
	/// <param name="services">DI サービスコレクション。</param>
	/// <returns>メソッドチェーン用に <paramref name="services"/> を返します。</returns>
	public static IServiceCollection AddPages(this IServiceCollection services)
	{
		services.AddNavigationPage<HomePage, HomePageViewModel>(ServiceLifetime.Singleton);
		services.AddNavigationPage<TagPage, TagPageViewModel>(ServiceLifetime.Singleton);
		services.AddScoped<TagRepository>();
		services.AddScoped<TagEditor>();
		services.AddScoped<TagManager>();
		services.AddScoped<ThumbnailManager>();
		services.AddScoped<MangaBinderManager>();
		services.AddScoped<MangaSeriesManager>();
		services.AddScoped<NewSeriesCoordinator>();
		services.AddKeyedScoped<ISeriesSaveManager, NewSeriesSaveManager>(SeriesSaveType.New);
		services.AddKeyedScoped<ISeriesSaveManager, ExistingSeriesSaveManager>(SeriesSaveType.Existing);
		services.AddKeyedScoped<ISeriesSaveManager, WorkSeriesSaveManager>(SeriesSaveType.Work);
		services.AddNavigationPage<StartPage, StartPageViewModel>(ServiceLifetime.Singleton);
		services.AddNavigationPage<VolumeSelectionPage, VolumeSelectionPageViewModel>(ServiceLifetime.Singleton);
		services.AddNavigationPage<SeriesInspectionPage, SeriesInspectionPageViewModel>(ServiceLifetime.Singleton);
		services.AddNavigationPage<ImageSplitterPage, ImageSplitterPageViewModel>(ServiceLifetime.Transient);
		services.AddNavigationPage<MaintenancePage, MaintenancePageViewModel>(ServiceLifetime.Singleton);
		services.AddNavigationPage<EditorPage, EditorPageViewModel>(ServiceLifetime.Transient);
		services.AddNavigationPage<SettingsPage, SettingsPageViewModel>(ServiceLifetime.Singleton);
		services.AddScoped<ThumbnailPicker>();
		services.AddScoped<IThumbnailImageProcessor, ThumbnailImageProcessor>();
		services.AddScoped<OwnedVolumeEstimator>();
		services.AddSingleton<IContentDialogService, ContentDialogService>();
		services.AddScoped<VolumeFileNameNormalizer>();
		services.AddSingleton<ThumbnailImageLoader>();
		services.AddSingleton<ThumbnailImageConverter>();
		services.AddSingleton<ThumbnailPreviewOrDefaultConverter>();

		services.AddSingleton<BindingStore>();
		services.AddSingleton<ShellIconCache>();
		services.AddSingleton<EditorStore>();
		services.AddSingleton<TagStore>();
		services.AddSingleton<MangaSeriesStore>();
		services.AddSingleton<MaintenanceSeriesViewModelStore>();
		services.AddSingleton<BindingQueueStore>();
		services.AddSingleton<StartPageCardStore>();
		services.AddSingleton<HomeSeriesCardStore>();
		services.AddScoped<BindingStoreRepository>();
		services.AddScoped<BindingQueueDispatcher>();
		services.AddScoped<BindingQueueManager>();
		services.AddScoped<BindingRepository>();
		services.AddScoped<BindingManager>();
		services.AddScoped<BindingCancelViewModel>();

		services.AddScoped<MaterialArchiveExtractor>();
		services.AddScoped(sp => new MaterialArchiveRepository(sp.GetRequiredService<AppSettings>().ConnectionString));
		services.AddScoped<SeriesMaterialFolderLoader>();
		services.AddScoped<VolumeSelectionManager>();
		services.AddScoped<ArchiveCompareCoordinator>();
		services.AddScoped<ExpandedVolumeSelectionCoordinator>();
		services.AddScoped<SeriesMemoManager>();
		services.AddTransient<MemoEditButtonViewModel>();
		services.AddTransient<BindingHistoryListViewModel>();
		services.AddScoped<SeriesInspectionManager>();
		services.AddScoped<SplitImageProcessor>();
		services.AddScoped<ImageSplitterManager>();
		services.AddScoped<BindingThumbnailImageProcessor>();
		services.AddScoped<VolumeCardThumbnailLoader>();
		services.AddScoped<ImageSplitterThumbnailLoader>();
		services.AddScoped<ImageSplitterPreviewImageLoader>();
		services.AddKeyedScoped<IMaterialExtractor, ArchiveMaterialExtractor>(MaterialSourceType.Archive);
		services.AddKeyedScoped<IMaterialExtractor, FolderMaterialExtractor>(MaterialSourceType.Folder);
		services.AddKeyedScoped<IMaterialExtractor, EpubMaterialExtractor>(MaterialSourceType.Epub);
		services.AddKeyedScoped<IMaterialExtractor, ExpandedFolderExtractor>(MaterialSourceType.ExpandedFolder);
		services.AddScoped<BindingImageProcessor>();
		services.AddScoped<BindingArchiver>();
		services.AddScoped<MaterialFolderOpener>();
		services.AddScoped<BindingFolderOpener>();
		services.AddScoped<MaterialManager>();
		services.AddScoped<ThemeBackgroundColorInitializer>();

		return services;
	}
}
