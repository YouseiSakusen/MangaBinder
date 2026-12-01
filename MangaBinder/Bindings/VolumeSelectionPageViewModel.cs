using MangaBinder.Bindings.Inspection;
using MangaBinder.Controls;
using MangaBinder.Helpers;
using MangaBinder.Settings;
using Microsoft.Extensions.DependencyInjection;
using ObservableCollections;
using R3;
using System.Diagnostics;
using System.IO;
using Wpf.Ui;
using Wpf.Ui.Controls;
using HalationGhost.Wpf.Ui;
using HalationGhost.Wpf.Ui.Shell;

namespace MangaBinder.Bindings;

/// <summary>
/// 製本工程-巻選択画面の ViewModel です。
/// </summary>
public class VolumeSelectionPageViewModel : BindingPageViewModelBase, IDataInitializable
{
    /// <summary>スコープファクトリー。</summary>
    private readonly IServiceScopeFactory serviceScopeFactory;

    /// <summary>コンテントダイアログサービス。</summary>
    private readonly IContentDialogService contentDialogService;

    /// <summary>スナックバーサービス。</summary>
    private readonly ISnackbarService snackbarService;

    /// <summary>ローディングサービス。</summary>
    private readonly LoadingService loadingService;

    private DisposableBag disposableBag;

    /// <summary>Root.Children 直下のフォルダ数を取得します。</summary>
    public IReadOnlyBindableReactiveProperty<int> MaterialFolderCount => this.bindingStore.MaterialFolderCount;

    /// <summary>Root.Children 直下の圧縮ファイル数を取得します。</summary>
    public IReadOnlyBindableReactiveProperty<int> MaterialArchiveCount => this.bindingStore.MaterialArchiveCount;

    /// <summary>Root.Children 直下の圧縮ファイルの合計物理ファイルサイズ（バイト）を取得します。</summary>
    public IReadOnlyBindableReactiveProperty<long> MaterialArchiveTotalBytes => this.bindingStore.MaterialArchiveTotalBytes;

    /// <summary>Root.Children 直下の EPUB 数を取得します。</summary>
    public IReadOnlyBindableReactiveProperty<int> MaterialEpubCount => this.bindingStore.MaterialEpubCount;

    /// <summary>Root.Children 直下の素材総数（フォルダ + 圧縮ファイル + EPUB）を取得します。</summary>
    public IReadOnlyBindableReactiveProperty<int> MaterialTotalCount => this.bindingStore.MaterialTotalCount;

    /// <summary>選択済みの巻の合計画像ファイルサイズ（バイト）を取得します。</summary>
    public IReadOnlyBindableReactiveProperty<long> SelectedVolumeTotalImageBytes => this.bindingStore.SelectedVolumeTotalImageBytes;

    /// <summary>次工程へ進めるかどうかを取得します。</summary>
    public IReadOnlyBindableReactiveProperty<bool> CanGoNext => this.bindingStore.CanGoNext;

    /// <summary>ヌケ巻バッジに表示する文字列（例：ヌケ：3巻、8巻）を取得します。</summary>
    public IReadOnlyBindableReactiveProperty<string> MissingVolumeNumbersText { get; }

    /// <summary>ヌケ巻が存在するかどうかを取得します。</summary>
    public IReadOnlyBindableReactiveProperty<bool> HasMissingVolumeNumbers { get; }

    /// <summary>重複巻バッジに表示する文字列（例：重複：5巻）を取得します。</summary>
    public IReadOnlyBindableReactiveProperty<string> DuplicateVolumeNumbersText { get; }

    /// <summary>重複巻が存在するかどうかを取得します。</summary>
    public IReadOnlyBindableReactiveProperty<bool> HasDuplicateVolumeNumbers { get; }

    /// <summary>素材に NestedArchive（アーカイブ内のアーカイブ）が含まれているかどうかを取得します。</summary>
    public IReadOnlyBindableReactiveProperty<bool> HasNestedArchive => this.bindingStore.HasNestedArchive;

    /// <summary>巻フォルダ名の桁数を取得します（1, 2, 3 など）。</summary>
    public BindableReactiveProperty<int> VolumeFolderDigits => this.bindingStore.VolumeFolderDigits;

    /// <summary>巻フォルダ名の桁数選択肢一覧を取得します。</summary>
    public IReadOnlyList<VolumeFolderDigitOption> VolumeFolderDigitOptions => this.bindingStore.VolumeFolderDigitOptions;

    /// <summary>次工程へ進むコマンドを取得します。</summary>
    public ReactiveCommand GoNextCommand { get; }

    /// <summary>前画面へ戻るコマンドを取得します。</summary>
    public ReactiveCommand GoBackCommand { get; }

    /// <summary>製本をキャンセルするコマンドを取得します。</summary>
    public ReactiveCommand CancelCommand { get; }

    /// <summary>指定された MaterialItemViewModel の選択状態を反転するコマンドを取得します。</summary>
    public ReactiveCommand<MaterialItemViewModel> ToggleMaterialSelectionCommand { get; }

    /// <summary>Reactive側の右ListView で現在選択中の項目を取得または設定します。</summary>
    public BindableReactiveProperty<BindingVolumeViewModel?> SelectedBindingVolume { get; }

    /// <summary>現在選択中の SelectedBindingVolume を選択巻一覧から除外するコマンドを取得します。</summary>
    public ReactiveCommand RemoveSelectedBindingVolumeCommand { get; }

    /// <summary>指定された MaterialItemViewModel を削除するコマンドを取得します。</summary>
    public ReactiveCommand<MaterialItemViewModel> DeleteMaterialCommand { get; }

    /// <summary>圧縮ファイル比較Dialogを開くコマンドを取得します。</summary>
    public ReactiveCommand<Unit> ArchiveCompareCommand { get; }

    /// <summary>展開済み巻追加Dialogを開くコマンドを取得します。</summary>
    public ReactiveCommand<Unit> AddExpandedVolumeCommand { get; }

    /// <summary>素材フォルダを開くコマンドを取得します。</summary>
    public ReactiveCommand<Unit> OpenMaterialFolderCommand { get; }

    /// <summary>Reactive側の新しい素材 TreeView の DragHandler を取得します。</summary>
    public MaterialItemDragHandler MaterialItemDragHandler { get; } = new MaterialItemDragHandler();

    /// <summary>Reactive側の新しい選択巻一覧の DropHandler を取得します。</summary>
    public BindingVolumeDropHandler BindingVolumeDropHandler { get; }

    /// <summary>Reactive側の新しい選択巻一覧除外領域の DropHandler を取得します。</summary>
    public BindingVolumeRemoveDropHandler BindingVolumeRemoveDropHandler { get; }

    /// <summary>Reactive側の新しい素材ツリーの ViewModel 一覧を取得します。</summary>
    public NotifyCollectionChangedSynchronizedViewList<MaterialItemViewModel> MaterialItems { get; }

    /// <summary>Reactive側の新しい選択巻一覧の ViewModel 一覧を取得します。</summary>
    public NotifyCollectionChangedSynchronizedViewList<BindingVolumeViewModel> BindingVolumes { get; }

    /// <summary>内部保持する新しい素材ツリーの synchronized view。</summary>
    private ISynchronizedView<MaterialItem, MaterialItemViewModel>? materialItemsView;

    /// <summary>内部保持する新しい選択巻一覧の synchronized view。</summary>
    private ISynchronizedView<BindingVolume, BindingVolumeViewModel>? bindingVolumesView;

    /// <summary>
    /// <see cref="VolumeSelectionPageViewModel"/> の新しいインスタンスを初期化します。
    /// </summary>
    /// <param name="bindingStore">製本工程の正本状態ストア。</param>
    /// <param name="serviceScopeFactory">スコープファクトリー。</param>
    /// <param name="navigationService">ナビゲーションサービス。</param>
    /// <param name="contentDialogService">コンテントダイアログサービス。</param>
    /// <param name="snackbarService">スナックバーサービス。</param>
    /// <param name="thumbnailImageLoader">サムネイル画像ローダー。</param>
    /// <param name="loadingService">ローディングサービス。</param>
    /// <param name="shellIconCache">Windows の関連付けアイコンのキャッシュ。</param>
    public VolumeSelectionPageViewModel(
        BindingStore bindingStore,
        IServiceScopeFactory serviceScopeFactory,
        INavigationService navigationService,
        IContentDialogService contentDialogService,
        ISnackbarService snackbarService,
        ThumbnailImageLoader thumbnailImageLoader,
        LoadingService loadingService,
        ShellIconCache shellIconCache)
        : base(bindingStore, navigationService, thumbnailImageLoader)
    {
        this.serviceScopeFactory = serviceScopeFactory;
        this.contentDialogService = contentDialogService;
        this.snackbarService = snackbarService;
        this.loadingService = loadingService;

        // BindingStore の判定結果から、巻選択画面のバッジ表示用の状態を導出
        this.MissingVolumeNumbersText = this.bindingStore.MissingVolumeNumbers
            .AsObservable()
            .Select(volumeNumbers => this.formatVolumeNumbersText("ヌケ", volumeNumbers))
            .ToReadOnlyBindableReactiveProperty("ヌケ：なし")
            .AddTo(ref this.disposableBag);

        this.HasMissingVolumeNumbers = this.bindingStore.MissingVolumeNumbers
            .AsObservable()
            .Select(volumeNumbers => volumeNumbers.Count > 0)
            .ToReadOnlyBindableReactiveProperty(false)
            .AddTo(ref this.disposableBag);

        this.DuplicateVolumeNumbersText = this.bindingStore.DuplicateVolumeNumbers
            .AsObservable()
            .Select(volumeNumbers => this.formatVolumeNumbersText("重複", volumeNumbers))
            .ToReadOnlyBindableReactiveProperty("重複：なし")
            .AddTo(ref this.disposableBag);

        this.HasDuplicateVolumeNumbers = this.bindingStore.DuplicateVolumeNumbers
            .AsObservable()
            .Select(volumeNumbers => volumeNumbers.Count > 0)
            .ToReadOnlyBindableReactiveProperty(false)
            .AddTo(ref this.disposableBag);

        this.GoNextCommand = new ReactiveCommand()
            .AddTo(ref this.disposableBag);
        this.GoNextCommand.Subscribe(_ => this.executeGoNextAsync())
            .AddTo(ref this.disposableBag);

        this.GoBackCommand = new ReactiveCommand()
            .AddTo(ref this.disposableBag);
        this.GoBackCommand.Subscribe(_ => this.executeGoBack())
            .AddTo(ref this.disposableBag);

        this.CancelCommand = new ReactiveCommand()
            .AddTo(ref this.disposableBag);
        this.CancelCommand.Subscribe(async _ => await this.executeCancelAsync())
            .AddTo(ref this.disposableBag);

        this.ToggleMaterialSelectionCommand = new ReactiveCommand<MaterialItemViewModel>()
            .AddTo(ref this.disposableBag);
        this.ToggleMaterialSelectionCommand.Subscribe(item => this.toggleMaterialSelection(item))
            .AddTo(ref this.disposableBag);

        // Reactive側の新除外操作コマンドを初期化
        this.SelectedBindingVolume = new BindableReactiveProperty<BindingVolumeViewModel?>(null)
            .AddTo(ref this.disposableBag);

        this.RemoveSelectedBindingVolumeCommand = new ReactiveCommand()
            .AddTo(ref this.disposableBag);
        this.RemoveSelectedBindingVolumeCommand.Subscribe(_ =>
        {
            var selectedVolume = this.SelectedBindingVolume.Value;
            if (selectedVolume is not null)
            {
                this.removeBindingVolume(selectedVolume);
            }
        })
        .AddTo(ref this.disposableBag);

        this.DeleteMaterialCommand = new ReactiveCommand<MaterialItemViewModel>()
            .AddTo(ref this.disposableBag);
        this.DeleteMaterialCommand.Subscribe(item => this.executeDeleteMaterialAsync(item))
            .AddTo(ref this.disposableBag);

        // ArchiveCompareCommand を初期化
        var canCompareArchives = this.bindingStore.MaterialArchiveCount
            .AsObservable()
            .Select<int, bool>(count => count >= 2);

        this.ArchiveCompareCommand =
            new ReactiveCommand<Unit>(
                canCompareArchives,
                initialCanExecute: false)
            .AddTo(ref this.disposableBag);

        this.ArchiveCompareCommand
            .Subscribe(async _ => await this.openArchiveCompareAsync())
            .AddTo(ref this.disposableBag);

        this.AddExpandedVolumeCommand = new ReactiveCommand<Unit>(
                this.bindingStore.ExpandedVolumes
                    .ObserveCountChanged(notifyCurrentCount: true)
                    .Select(count => count > 0),
                initialCanExecute: false)
            .AddTo(ref this.disposableBag);

        this.AddExpandedVolumeCommand
            .Subscribe(async _ => await this.openExpandedVolumeSelectionAsync())
            .AddTo(ref this.disposableBag);

        // OpenMaterialFolderCommand を初期化
        var canOpenMaterialFolder = this.bindingStore.BindingTarget
            .AsObservable()
            .Select(target =>
                target?.Series.PrimaryMaterialSource is not null);

        this.OpenMaterialFolderCommand =
            new ReactiveCommand<Unit>(
                canOpenMaterialFolder,
                initialCanExecute: false)
            .AddTo(ref this.disposableBag);

        this.OpenMaterialFolderCommand
            .Subscribe(async _ => await this.openMaterialFolderAsync())
            .AddTo(ref this.disposableBag);

        // Reactive側の新素材ツリーを初期化
        // BindingStore.Materials から MaterialItemViewModel へ変換
        var materialItemsView = this.bindingStore.Materials
            .CreateView(material => new MaterialItemViewModel(material, shellIconCache));

        this.materialItemsView = materialItemsView;

        this.MaterialItems = materialItemsView
            .ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            .AddTo(ref this.disposableBag);

        // ViewChanged イベントで削除・置換・ソート時に ViewModel を Dispose
        materialItemsView.ViewChanged += this.onMaterialItemsViewChanged;

        // Reactive側の新選択巻一覧を初期化
        // BindingStore.BindingVolumes から BindingVolumeViewModel へ変換
        var bindingVolumesView = this.bindingStore.BindingVolumes
            .CreateView(bindingVolume => new BindingVolumeViewModel(bindingVolume));

        this.bindingVolumesView = bindingVolumesView;

        this.BindingVolumes = bindingVolumesView
            .ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            .AddTo(ref this.disposableBag);

        // ViewChanged イベントで除外・置換時に BindingVolumeViewModel の購読を Dispose
        bindingVolumesView.ViewChanged += this.onBindingVolumesViewChanged;

        // Reactive側の新しいD&D Handlerを初期化
        this.BindingVolumeDropHandler = new BindingVolumeDropHandler(
            (item, insertIndex) => this.selectMaterialFromDrop(item, insertIndex),
            (item, newIndex) => this.moveBindingVolumeFromDrop(item, newIndex));

        this.BindingVolumeRemoveDropHandler = new BindingVolumeRemoveDropHandler(
            item => this.removeBindingVolume(item));
    }

    /// <inheritdoc/>
    public async ValueTask InitializeDataAsync()
    {
        // UI 状態をリセット
        this.SelectedBindingVolume.Value = null;

        // VolumeSelectionManager で新 Reactive 側の素材初期化を実行
        await this.initializeMaterialsAsync();
    }

    /// <summary>
    /// 素材フォルダを非同期で読み込みます。
    /// </summary>
	/// <inheritdoc/>
	public override void Dispose()
	{
		// MaterialItems の全子 ViewModel を破棄
		foreach (var viewModel in this.MaterialItems)
		{
			viewModel?.Dispose();
		}

		// materialItemsView への参照をクリア
		this.materialItemsView = null;

		// BindingVolumesView の参照をクリア
		// BindingVolumeViewModel は BindingVolume を所有しないが、BindingVolume.CurrentMaterial への購読を保持するため
		// ViewChanged の購読を解除したうえで、残っている ViewModel の購読を Dispose する
		if (this.bindingVolumesView is not null)
		{
			this.bindingVolumesView.ViewChanged -= this.onBindingVolumesViewChanged;
			foreach (var viewModel in this.BindingVolumes.ToArray())
			{
				viewModel?.Dispose();
			}
		}

		this.bindingVolumesView = null;

		this.disposableBag.Dispose();
		base.Dispose();
	}

	/// <summary>
	/// 巻番号の一覧を「ラベル：3巻、8巻」形式の文字列に変換します。該当がない場合は「ラベル：なし」を返します。
	/// </summary>
	/// <param name="label">先頭に付与するラベル。</param>
	/// <param name="volumeNumbers">昇順の巻番号一覧。</param>
	/// <returns>バッジ表示用の文字列。</returns>
	private string formatVolumeNumbersText(string label, IReadOnlyList<decimal> volumeNumbers)
	{
		return volumeNumbers.Count == 0
			? $"{label}：なし"
			: $"{label}：{string.Join("、", volumeNumbers.Select(volumeNumber => $"{volumeNumber:0.#}巻"))}";
	}

	/// <summary>
	/// 圧縮ファイル比較Dialog
	/// </summary>
	private async Task openArchiveCompareAsync()
	{
		using var scope = this.serviceScopeFactory.CreateScope();
		var coordinator =
			scope.ServiceProvider.GetRequiredService<ArchiveCompareCoordinator>();

		await coordinator.StartAsync();
	}

	/// <summary>
	/// 展開済み巻追加Dialogを表示します。
	/// </summary>
	private async Task openExpandedVolumeSelectionAsync()
	{
		using var scope = this.serviceScopeFactory.CreateScope();
		var coordinator =
			scope.ServiceProvider.GetRequiredService<ExpandedVolumeSelectionCoordinator>();

		await coordinator.ShowAsync();
	}

	/// <summary>
	/// 素材フォルダを非同期で開きます。
	/// </summary>
	private async Task openMaterialFolderAsync()
	{
		var primarySource =
			this.bindingStore.BindingTarget.Value?.Series.PrimaryMaterialSource;

		if (primarySource is null)
			return;

		using var scope = this.serviceScopeFactory.CreateScope();

		var opener =
			scope.ServiceProvider.GetRequiredService<MaterialFolderOpener>();

		await opener.OpenAsync(primarySource);
	}

	/// <summary>
	/// 選択済み巻を収集してバリデーション後に次画面へ遷移します。
	/// </summary>
	private async void executeGoNextAsync()
	{
		// VolumeSelectionManager を解決して検証を実行
		VolumeSelectionValidationResult validationResult;

		using (var scope = this.serviceScopeFactory.CreateScope())
		{
			var volumeSelectionManager = scope.ServiceProvider.GetRequiredService<VolumeSelectionManager>();
			validationResult = volumeSelectionManager.ValidateVolumeSelection();
		}

		// Error 処理
		switch (validationResult.Error)
		{
			case VolumeSelectionValidationError.None:
				// 次の Warning 判定へ進む
				break;

			case VolumeSelectionValidationError.ExpandedFolderUnavailable:
				await ContentDialogHelper.ShowErrorAsync(
					this.contentDialogService,
					"ワークフォルダが設定されていないか、存在しません。\n設定画面で確認してください。");
				return;

			case VolumeSelectionValidationError.NoVolumes:
				await ContentDialogHelper.ShowErrorAsync(
					this.contentDialogService,
					"製本対象が選択されていません。");
				return;

			case VolumeSelectionValidationError.VolumeNumberMissing:
				await ContentDialogHelper.ShowErrorAsync(
					this.contentDialogService,
					"巻番号が未入力の項目があります。");
				return;

			case VolumeSelectionValidationError.DuplicateVolumeNumbers:
				{
					var duplicateText = string.Join(", ", 
						validationResult.DuplicateVolumeNumbers.Select(n => $"{n:0.#}巻"));
					var snackbarMessage = $"巻番号が重複しています：{duplicateText}";

					this.snackbarService.Show(
						"巻番号が重複しています",
						snackbarMessage,
						ControlAppearance.Danger,
						new SymbolIcon { Symbol = SymbolRegular.Warning24 },
						TimeSpan.MaxValue);
					return;
				}

			case VolumeSelectionValidationError.ExpandedVolumeFolderMissing:
				this.snackbarService.Show(
					"展開先に存在しない巻フォルダを除外しました",
					"展開先由来の巻フォルダが見つからないため、製本対象巻一覧から除外しました。",
					ControlAppearance.Caution,
					new SymbolIcon { Symbol = SymbolRegular.Warning24 },
					TimeSpan.MaxValue);
				return;

			default:
				throw new InvalidOperationException(
					$"想定外の VolumeSelectionValidationError 値が返されました: {validationResult.Error}");
		}

		// Warning 処理（Error == None の場合のみ）
		switch (validationResult.Warning)
		{
			case VolumeSelectionValidationWarning.None:
				// 警告なし。そのまま次工程処理へ進む
				break;

			case VolumeSelectionValidationWarning.MissingVolume:
				{
					var confirmed = await ContentDialogHelper.ShowConfirmAsync(
						this.contentDialogService,
						"確認",
						$"{Constants.Messages.MissingVolume}\n{Constants.Messages.ContinueConfirmation}",
						"続行");
					if (!confirmed)
						return;
					break;
				}

			default:
				throw new InvalidOperationException(
					$"想定外の VolumeSelectionValidationWarning 値が返されました: {validationResult.Warning}");
		}

		// ① 遷移
		this.navigationService.NavigateWithHierarchy(typeof(SeriesInspectionPage));
	}

    /// <summary>
    /// 指定された MaterialItemViewModel の選択状態を反転します。
    /// VolumeSelectionManager をスコープ内で解決して選択操作を実行します。
    /// </summary>
    private async void toggleMaterialSelection(MaterialItemViewModel item)
    {
        if (item.Material.IsChecked.Value)
        {
            this.unselectMaterial(item.Material);
            return;
        }

        using var scope = this.serviceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<VolumeSelectionManager>();
        await manager.ToggleMaterialSelectionAsync(item.Material, item.IsSelectionOverrideEnabled.Value);
    }

    /// <summary>
    /// 指定した MaterialItem の選択を解除します。
    /// 論理的な除外のみを行い、展開先の物理フォルダは削除しません。
    /// </summary>
    /// <param name="material">選択解除対象の MaterialItem。</param>
    private void unselectMaterial(MaterialItem material)
    {
        using var scope = this.serviceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<VolumeSelectionManager>();
        manager.UnselectMaterial(material);
    }

    /// <summary>
    /// 指定された BindingVolumeViewModel を選択巻一覧から除外します。
    /// VolumeSelectionManager をスコープ内で解決して除外操作を実行します。
    /// </summary>
    private void removeBindingVolume(BindingVolumeViewModel item)
    {
        this.unselectMaterial(item.Material);
    }

    /// <summary>
    /// D&D により TreeView から選択巻一覧へドロップされた MaterialItemViewModel を処理します。
    /// VolumeSelectionManager.SelectMaterial() を呼び出して選択します。
    /// </summary>
    /// <param name="item">ドロップされた MaterialItemViewModel。</param>
    /// <param name="insertIndex">ユーザーがドロップした挿入位置。</param>
    private void selectMaterialFromDrop(MaterialItemViewModel item, int insertIndex)
    {
        using var scope = this.serviceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<VolumeSelectionManager>();
        manager.SelectMaterial(item.Material, item.IsSelectionOverrideEnabled.Value, insertIndex);
    }

    /// <summary>
    /// D&D により選択巻一覧内で並び替えされた BindingVolumeViewModel を処理します。
    /// VolumeSelectionManager.MoveBindingVolume() を呼び出して移動します。
    /// </summary>
    /// <param name="item">移動対象の BindingVolumeViewModel。</param>
    /// <param name="newIndex">移動先のインデックス。</param>
    private void moveBindingVolumeFromDrop(BindingVolumeViewModel item, int newIndex)
    {
        using var scope = this.serviceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<VolumeSelectionManager>();
        manager.MoveBindingVolume(item.BindingVolume, newIndex);
    }

    /// <summary>
    /// MaterialItems の ViewChanged イベント ハンドラ。
    /// ISynchronizedView での削除・置換・ソート時に MaterialItemViewModel を適切に Dispose する。
    /// </summary>
    private void onMaterialItemsViewChanged(in SynchronizedViewChangedEventArgs<MaterialItem, MaterialItemViewModel> e)
    {
        switch (e.Action)
        {
            case System.Collections.Specialized.NotifyCollectionChangedAction.Remove:
                // 削除された MaterialItemViewModel を Dispose
                if (e.IsSingleItem)
                {
                    e.OldItem.View?.Dispose();
                }
                else
                {
                    foreach (var viewModel in e.OldViews)
                    {
                        viewModel?.Dispose();
                    }
                }
                break;

            case System.Collections.Specialized.NotifyCollectionChangedAction.Replace:
                // 置換前の MaterialItemViewModel を Dispose
                if (e.IsSingleItem)
                {
                    e.OldItem.View?.Dispose();
                }
                else
                {
                    foreach (var viewModel in e.OldViews)
                    {
                        viewModel?.Dispose();
                    }
                }
                break;

            case System.Collections.Specialized.NotifyCollectionChangedAction.Reset:
                // Reset は Sort / Reverse / Clear の場合が考えられる
                // IsClear で判定し、Clear の場合だけ旧 MaterialItemViewModel を Dispose
                if (e.SortOperation.IsClear)
                {
                    foreach (var viewModel in e.OldViews)
                    {
                        viewModel?.Dispose();
                    }
                }
                // Sort / Reverse の場合は現在有効な MaterialItemViewModel を Dispose しない
                break;
        }
    }

    /// <summary>
    /// BindingVolumes の ViewChanged イベント ハンドラ。
    /// 除外・置換・クリア時に、取り除かれた BindingVolumeViewModel の Reactive 購読を Dispose する。
    /// Sort / Reverse では現在有効な BindingVolumeViewModel を Dispose しない。
    /// </summary>
    private void onBindingVolumesViewChanged(in SynchronizedViewChangedEventArgs<BindingVolume, BindingVolumeViewModel> e)
    {
        switch (e.Action)
        {
            case System.Collections.Specialized.NotifyCollectionChangedAction.Remove:
            case System.Collections.Specialized.NotifyCollectionChangedAction.Replace:
                if (e.IsSingleItem)
                {
                    e.OldItem.View?.Dispose();
                }
                else
                {
                    foreach (var viewModel in e.OldViews)
                    {
                        viewModel?.Dispose();
                    }
                }
                break;

            case System.Collections.Specialized.NotifyCollectionChangedAction.Reset:
                if (e.SortOperation.IsClear)
                {
                    foreach (var viewModel in e.OldViews)
                    {
                        viewModel?.Dispose();
                    }
                }
                break;
        }
    }

    /// <summary>
    /// VolumeSelectionManager を使用して素材を初期化します。
    /// LoadingService でロードを表示しながら、method-local scope で Manager を解決します。
    /// </summary>
    private async ValueTask initializeMaterialsAsync()
    {
        string? mismatchedVersion = null;
        using (this.loadingService.Begin("素材を解析しています..."))
        {
            // UI描画機会を確保
            await Task.Yield();

            // method-local DI scope で VolumeSelectionManager を解決
            using var scope = this.serviceScopeFactory.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<VolumeSelectionManager>();

            // Manager.InitializeAsync() を呼び出して素材初期化
            var result = await manager.InitializeAsync(CancellationToken.None);

            // 初期化結果をチェックしてエラー処理・警告を実行
            if (result.Status == MaterialFolderStatus.DriveNotReady)
            {
                var driveLetter = string.IsNullOrEmpty(result.TargetPath)
                    ? string.Empty
                    : Path.GetPathRoot(result.TargetPath) ?? string.Empty;
                var driveMessage = string.IsNullOrEmpty(driveLetter)
                    ? "ドライブの接続を確認してください。"
                    : $"ドライブ({driveLetter})の接続を確認してください。";
                this.snackbarService.Show(
                    "ドライブが接続されていません",
                    driveMessage,
                    ControlAppearance.Caution,
                    new SymbolIcon { Symbol = SymbolRegular.Warning24 },
                    TimeSpan.MaxValue);
                return;
            }

            if (result.Status == MaterialFolderStatus.NoMaterialSource ||
                result.Status == MaterialFolderStatus.MaterialSourceNotFound)
            {
                this.snackbarService.Show(
                    "素材フォルダが見つかりません",
                    "素材フォルダが存在しません。",
                    ControlAppearance.Danger,
                    new SymbolIcon { Symbol = SymbolRegular.ErrorCircle24 },
                    TimeSpan.MaxValue);
                return;
            }

            // Success の場合は BindingStore.Materials が既に更新されており、
            // MaterialItems（Projection）が自動的に更新される
            // BindingStore の派生状態が自動的に更新される
            mismatchedVersion = result.MismatchedBindingSettingsVersion;
        }

        if (mismatchedVersion is not null)
        {
            await ContentDialogHelper.ShowErrorAsync(
                this.contentDialogService,
                $"保存されている製本設定のバージョンが、アプリの対応バージョンと異なるため復元しませんでした。\n\n保存されているバージョン：{mismatchedVersion}\nアプリの対応バージョン：{Constants.CurrentBindingSettingsVersion}",
                "製本設定を復元できません");
        }
    }

    /// <summary>
    /// 指定された MaterialItemViewModel を削除するための非同期処理を実行します。
    /// ContentDialog で削除方法を確認し、VolumeSelectionManager.DeleteMaterial を呼び出します。
    /// </summary>
    /// <param name="item">削除対象の MaterialItemViewModel。</param>
    private async void executeDeleteMaterialAsync(MaterialItemViewModel item)
    {
        // 対象確認
        if (item is null || !item.CanDeleteMaterial)
        {
            return;
        }

        // ContentDialog を生成
        var dialog = new ContentDialog
        {
            Title = "素材を削除",
            Content = $"「{item.Material.Name}」を削除します。\n\n" +
                      "製本対象の巻に含まれている場合は、製本対象からも削除されます。",
            PrimaryButtonText = "完全に削除する",
            SecondaryButtonText = "ごみ箱に入れる",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary
        };

        // ContentDialog を表示
        var result = await this.contentDialogService.ShowAsync(
            dialog,
            CancellationToken.None);

        // ユーザーが選択した削除方法を決定
        bool sendToRecycleBin;
        switch (result)
        {
            case ContentDialogResult.Primary:
                // 完全削除
                sendToRecycleBin = false;
                break;

            case ContentDialogResult.Secondary:
                // ごみ箱へ移動
                sendToRecycleBin = true;
                break;

            case ContentDialogResult.None:
            default:
                // キャンセル
                return;
        }

        // Method-local scope で VolumeSelectionManager を取得
        using var scope = this.serviceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<VolumeSelectionManager>();

        // 削除対象素材から作成された選択済み巻の除外確認（1回のみ）
        var volumes = manager.FindBindingVolumesForDeletion(item.Material);
        if (volumes.Count > 0)
        {
            var numbers = string.Join("、", volumes
                .Select(v => v.VolumeNumber.Value)
                .OrderBy(n => n)
                .Select(n => $"{n}巻"));
            var excludeConfirmed = await ContentDialogHelper.ShowConfirmAsync(
                this.contentDialogService,
                "確認",
                $"以下の選択済巻を除外します。\n\n{numbers}\n\nよろしいですか？",
                "除外");
            if (!excludeConfirmed)
            {
                return;
            }

            // 展開済みWork巻フォルダの削除確認（1回のみ）
            if (volumes.Any(v => v.RequiresUnselectCleanup))
            {
                var cleanupConfirmed = await ContentDialogHelper.ShowConfirmAsync(
                    this.contentDialogService,
                    "確認",
                    "展開済みの巻フォルダも削除されます。\nよろしいですか？",
                    "削除");
                if (!cleanupConfirmed)
                {
                    return;
                }
            }
        }

        // DeleteMaterial() を実行
        bool succeeded;
        try
        {
            succeeded = await manager.DeleteMaterialAsync(item.Material, sendToRecycleBin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ContentDialogHelper.ShowErrorAsync(
                this.contentDialogService,
                $"展開済みフォルダを削除できなかったため、素材を削除できませんでした。\n{ex.Message}");
            return;
        }

        // 結果に応じて処理
        if (!succeeded)
        {
            // 削除失敗時は Snackbar を表示
            this.snackbarService.Show(
                "素材を削除できませんでした",
                Constants.Messages.MaterialInUse,
                ControlAppearance.Danger,
                new SymbolIcon { Symbol = SymbolRegular.ErrorCircle24 },
                TimeSpan.MaxValue);
            return;
        }

        // 削除成功時は成功通知なし、BindingStore の派生状態が自動的に更新される
    }

    /// <summary>
    /// <summary>
    /// ナビゲーション戻る処理を実行します。
    /// </summary>
    private void executeGoBack()
    {
        this.navigationService.GoBack();
    }

    /// <summary>
    /// 製本キャンセル処理を実行します。
    /// Scoped な BindingCancelViewModel を動的に生成して ShowAsync() を呼び出します。
    /// </summary>
    private async ValueTask executeCancelAsync()
    {
        using var scope = this.serviceScopeFactory.CreateScope();
        var viewModel = scope.ServiceProvider.GetRequiredService<BindingCancelViewModel>();
        await viewModel.ShowAsync();
    }
    }
