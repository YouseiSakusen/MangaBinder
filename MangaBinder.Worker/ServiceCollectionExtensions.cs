using MangaBinder.Bindings;
using MangaBinder.Helpers;
using MangaBinder.Jobs.Contexts;
using MangaBinder.Jobs.FolderScanners;
using MangaBinder.Jobs.GoogleBooks;
using MangaBinder.Jobs.LargeThumbnails;
using MangaBinder.Jobs.MaterialArchives;
using MangaBinder.Jobs.Settings;
using MangaBinder.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui;

namespace MangaBinder.Jobs;

/// <summary>
/// <see cref="IServiceCollection"/> の拡張メソッドを提供します。
/// </summary>
public static class ServiceCollectionExtensions
{
	/// <summary>
	/// ページ（View）と、ナビゲーションに必要なサービスを DI コンテナに登録します。
	/// </summary>
	/// <param name="services">DI サービスコレクション。</param>
	/// <returns>メソッドチェーン用に <paramref name="services"/> を返します。</returns>
	public static IServiceCollection AddPages(this IServiceCollection services)
	{
		services.AddNavigationPage<HomePage, HomePageViewModel>(ServiceLifetime.Singleton);
		services.AddNavigationPage<SettingsPage, SettingsPageViewModel>(ServiceLifetime.Singleton);
		services.AddSingleton<ISnackbarService, SnackbarService>();
		services.AddSingleton<IContentDialogService, ContentDialogService>();

		return services;
	}

	/// <summary>
	/// <see cref="WorkerContext"/> を Singleton で登録し、<see cref="IMangaBinderConfig"/> として同じインスタンスを解決できるようにします。
	/// <see cref="WorkerContext"/> の生成時に、対応拡張子を <see cref="SupportedExtensionHelper"/> へ初期化します。
	/// </summary>
	/// <param name="services">DI サービスコレクション。</param>
	/// <returns>メソッドチェーン用に <paramref name="services"/> を返します。</returns>
	public static IServiceCollection AddMangaWorkerContext(this IServiceCollection services)
	{
		services.AddSingleton(sp =>
		{
			var config = sp.GetRequiredService<IConfiguration>();
			var builder = new WorkerContextBuilder(config);
			var context = builder.BuildAsync().GetAwaiter().GetResult();
			SupportedExtensionHelper.Initialize(context.SupportedExtensions);
			return context;
		});

		services.AddSingleton<IMangaBinderConfig>(sp => sp.GetRequiredService<WorkerContext>());

		return services;
	}

	/// <summary>
	/// ジョブの監視・実行に必要なサービス（Repository、Service、Factory、Scheduler、各 <see cref="IJob"/>、<see cref="JobWatcher"/>）を DI コンテナに登録します。
	/// </summary>
	/// <param name="services">DI サービスコレクション。</param>
	/// <returns>メソッドチェーン用に <paramref name="services"/> を返します。</returns>
	public static IServiceCollection AddWorkerServices(this IServiceCollection services)
	{
		services.AddMangaWorkerContext();
		services.AddScoped<IFolderScannerRepository, FolderScannerRepository>();
		services.AddScoped<JobRepository>();
		services.AddScoped<JobQueueService>();
		services.AddScoped<JobScheduleRepository>();
		services.AddSingleton<JobScheduler>();
		services.AddScoped<IThumbnailImageProcessor, ThumbnailImageProcessor>();
		services.AddScoped<MaterialArchiveExtractor>();
		services.AddScoped(sp => new MaterialArchiveRepository(sp.GetRequiredService<WorkerContext>().ConnectionString));
		services.AddScoped<SeriesMaterialFolderLoader>();

		services.AddKeyedScoped<IThumbnailExtractor, ArchiveThumbnailExtractor>(FileType.Archive);
		services.AddKeyedScoped<IThumbnailExtractor, EpubThumbnailExtractor>(FileType.Epub);
		services.AddScoped<SeriesExtractorFactory>();
		services.AddScoped<ThumbnailCreator>();
		services.AddScoped<LargeThumbnailRepository>();
		services.AddScoped<MaterialArchiveScanRepository>();
		services.AddKeyedScoped<IJob, MaterialFolderScanner>(JobType.MaterialScan);
		services.AddKeyedScoped<IJob, BindingFolderScanner>(JobType.BindingScan);
		services.AddKeyedScoped<IJob, LargeThumbnailCreateJob>(JobType.LargeThumbnailCreate);
		services.AddScoped<IGoogleBooksImportRepository, GoogleBooksImportRepository>();
		services.AddHttpClient<GoogleBooksAgent>();
		services.AddScoped<GoogleBooksVolumeFilter>();
		services.AddScoped<GoogleBooksImporter>();
		services.AddScoped(sp =>
		{
			var context = sp.GetRequiredService<WorkerContext>();
			return new SharedSettingsRepository(context.ConnectionString);
		});
		services.AddKeyedScoped<IJob, GoogleBooksImportJob>(JobType.GoogleBooksImport);
		services.AddKeyedScoped<IJob, MaterialArchiveScanJob>(JobType.MaterialArchiveScan);
		services.AddHostedService<JobWatcher>();

		return services;
	}
}
