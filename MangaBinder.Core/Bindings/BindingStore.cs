using MangaBinder.Helpers;
using MangaBinder.Series;
using ObservableCollections;
using R3;

namespace MangaBinder.Bindings;

/// <summary>
/// 製本工程を画面間で共有する正本状態を保持する Store です。
/// </summary>
public class BindingStore : IDisposable
{
	private DisposableBag disposableBag;

	/// <summary>BindingVolumes に含まれる各 BindingVolume の VolumeNumber 購読。</summary>
	private readonly Dictionary<BindingVolume, IDisposable> volumeNumberSubscriptions = new();

	/// <summary>BindingVolumes に含まれる各 BindingVolume の Material 変更購読（合計画像サイズの再計算用）。</summary>
	private readonly Dictionary<BindingVolume, IDisposable> materialSubscriptions = new();

	/// <summary>
	/// <see cref="ExpandedVolume.CreateMaterial"/> で生成した、展開済み巻用 MaterialItem の所有リスト。
	/// 生成した MaterialItem の破棄責務はこの Store に集約します。
	/// </summary>
	private readonly List<MaterialItem> ownedExpandedMaterials = new();

	/// <summary>現在 Children.CollectionChanged を購読している Root の集合。</summary>
	private readonly HashSet<MaterialItem> subscribedRoots = new();

	/// <summary>Root.Children 直下のフォルダ数（内部状態）。</summary>
	private readonly BindableReactiveProperty<int> materialFolderCount;

	/// <summary>Root.Children 直下の圧縮ファイル数（内部状態）。</summary>
	private readonly BindableReactiveProperty<int> materialArchiveCount;

	/// <summary>Root.Children 直下の圧縮ファイルの合計物理ファイルサイズ（内部状態）。</summary>
	private readonly BindableReactiveProperty<long> materialArchiveTotalBytes;

	/// <summary>Root.Children 直下の EPUB 数（内部状態）。</summary>
	private readonly BindableReactiveProperty<int> materialEpubCount;

	/// <summary>選択済みの巻の合計画像ファイルサイズ（内部状態）。</summary>
	private readonly BindableReactiveProperty<long> selectedVolumeTotalImageBytes;

	/// <summary>次工程へ進めるかどうか（内部状態）。</summary>
	private readonly BindableReactiveProperty<bool> canGoNext;

	/// <summary>選択済み巻数テキスト（内部状態、「20巻」形式）。</summary>
	private readonly BindableReactiveProperty<string> selectedVolumeCountText;

	/// <summary>
	/// 現在の製本工程で扱っている BindingSeries を取得または設定します。
	/// </summary>
	public BindableReactiveProperty<BindingSeries?> BindingTarget { get; }

	/// <summary>
	/// 現在の製本対象作品に対応する、MangaSeriesStore 所有の共有 MangaSeriesViewModel を取得または設定します。
	/// このプロパティは BindingStore が所有しますが、値の MangaSeriesViewModel は Dispose しません。
	/// BindingTarget が null になると自動的に null へクリアされます。
	/// </summary>
	public BindableReactiveProperty<MangaSeriesNotifier?> BindingTargetViewModel { get; }

	/// <summary>
	/// 製本待ち作品のメモリ上の正本を取得します。
	/// 製本セッション（<see cref="BindingTarget"/> の変更）の初期化対象ではなく、アプリケーション実行中は保持され続けます。
	/// 変更は <see cref="AddToQueue"/> 等のメソッド経由で行います。
	/// </summary>
	public ObservableList<BindingSeries> Queue { get; } = new();

	/// <summary>製本待ち作品の件数を取得します。<see cref="Queue"/> の件数変更に自動追従します。</summary>
	public BindableReactiveProperty<int> QueueCount { get; }

	/// <summary>製本待ちが空であるかどうかを取得します。<see cref="Queue"/> の件数変更に自動追従します。</summary>
	public BindableReactiveProperty<bool> IsQueueEmpty { get; }

	/// <summary>
	/// 現在の見開き分割画面で扱う対象巻を取得または設定します。
	/// 値の切り替え時に、旧巻の画像は見開き分割対象を解除し、新巻の画像へデフォルトを適用します。
	/// </summary>
	public BindableReactiveProperty<BindingVolume?> SplitTargetVolume { get; }

	/// <summary>
	/// ImageSplitter で使用する編集用 BindingVolume Clone の保持先を取得します。
	/// BindingStore が所有し、SplitTargetVolume が null になった時点、または製本セッション初期化・Dispose 時に破棄されます。
	/// </summary>
	public ObservableList<BindingVolume> SplitVolumes { get; }

	private readonly Subject<BindingVolume> volumeUpdated = new();

	/// <summary>正本 BindingVolume が更新されたことの通知を取得します。</summary>
	public Observable<BindingVolume> VolumeUpdated => this.volumeUpdated;

	/// <summary>正本 BindingVolume が更新されたことを通知します。</summary>
	/// <param name="volume">更新された正本 BindingVolume。</param>
	public void NotifyVolumeUpdated(BindingVolume volume) => this.volumeUpdated.OnNext(volume);

	/// <summary>ImageSplitter の左右トリミング Maximum（px）を取得します。</summary>
	public BindableReactiveProperty<int> SplitTrimHorizontalMaximum { get; }

	/// <summary>ImageSplitter の上下トリミング Maximum（px）を取得します。</summary>
	public BindableReactiveProperty<int> SplitTrimVerticalMaximum { get; }

	/// <summary>ImageSplitter の SplitOffset Minimum（px）を取得します。</summary>
	public BindableReactiveProperty<int> SplitOffsetMinimum { get; }

	/// <summary>ImageSplitter の SplitOffset Maximum（px）を取得します。</summary>
	public BindableReactiveProperty<int> SplitOffsetMaximum { get; }

	/// <summary>直前の SplitTargetVolume。</summary>
	private BindingVolume? previousSplitTargetVolume;

	/// <summary>
	/// 巻選択工程で素材ツリーの正本を取得します。
	/// </summary>
	public ObservableList<MaterialItem> Materials { get; }

	/// <summary>
	/// 作品別の展開先フォルダ直下に存在する展開済み巻フォルダ一覧を、巻番号順で取得します。
	/// BindingStore が所有し、除外時・製本セッション終了時・Dispose 時に各 <see cref="ExpandedVolume"/> を破棄します。
	/// 元素材を表す <see cref="Materials"/> とは別の概念で、BindingVolumes は参照しません。
	/// </summary>
	public ObservableList<ExpandedVolume> ExpandedVolumes { get; }

	/// <summary>
	/// 巻選択工程で選択された巻一覧の正本を取得します。
	/// BindingVolumes 内の各 BindingVolume は、Materials 内の MaterialItem と同一インスタンスを参照します。
	/// </summary>
	public ObservableList<BindingVolume> BindingVolumes { get; }

	/// <summary>
	/// 製本用Workフォルダ内に作成する巻フォルダ名の巻番号桁数を取得します。
	/// </summary>
	public BindableReactiveProperty<int> VolumeFolderDigits { get; }

	/// <summary>
	/// 製本完了時に使用する出力 ZIP ファイル名を取得します。
	/// </summary>
	public BindableReactiveProperty<string> ZipOutputFileName { get; }

	/// <summary>
	/// 今回の製本セッションでZIPを作成するかどうかを取得または設定します。
	/// 初期値は true です。
	/// </summary>
	public BindableReactiveProperty<bool> CreateZip { get; }

	/// <summary>
	/// 製本完了後に出力先を開くかどうかを取得または設定します。
	/// 初期値は true です。
	/// </summary>
	public BindableReactiveProperty<bool> OpenOutputAfterCompletion { get; }

	/// <summary>
	/// 製本完了後に対象作品を製本待ちから削除するかどうかを取得または設定します。
	/// </summary>
	public BindableReactiveProperty<bool> RemoveFromBindingQueueAfterCompletion { get; }

	/// <summary>
	/// 巻選択工程を完了し、製本前確認工程へ到達済みかどうかを取得または設定します。
	/// </summary>
	public BindableReactiveProperty<bool> VolumeSelectionCompleted { get; }

	/// <summary>
	/// 現在の製本セッションについて、巻選択画面で使用する Materials 等の初期状態構築が正常完了済みかどうかを取得または設定します。
	/// </summary>
	public BindableReactiveProperty<bool> VolumeSelectionInitialized { get; }

	/// <summary>
	/// 現在の製本セッションの素材に NestedArchive（アーカイブ内のアーカイブ）が含まれているかどうかを取得または設定します。
	/// </summary>
	public BindableReactiveProperty<bool> HasNestedArchive { get; }

	/// <summary>
	/// Root.Children 直下のフォルダ数を取得します。
	/// Materials の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<int> MaterialFolderCount { get; }

	/// <summary>
	/// Root.Children 直下の圧縮ファイル数を取得します。
	/// Materials の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<int> MaterialArchiveCount { get; }

	/// <summary>
	/// Root.Children 直下の圧縮ファイルの合計物理ファイルサイズ（バイト）を取得します。
	/// Materials の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<long> MaterialArchiveTotalBytes { get; }

	/// <summary>
	/// Root.Children 直下の EPUB 数を取得します。
	/// Materials の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<int> MaterialEpubCount { get; }

	/// <summary>
	/// Root.Children 直下の素材総数（フォルダ + 圧縮ファイル + EPUB）を取得します。
	/// MaterialFolderCount、MaterialArchiveCount、MaterialEpubCount から CombineLatest で自動導出されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<int> MaterialTotalCount { get; }

	/// <summary>
	/// 選択済みの巻の合計画像ファイルサイズ（バイト）を取得します。
	/// BindingVolumes の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<long> SelectedVolumeTotalImageBytes { get; }

	/// <summary>
	/// BindingVolumes のうち IsBinding が true の巻のWork側画像合計サイズ（バイト）を取得します。
	/// 各 BindingVolume の IsBinding / ImageTotalBytes と BindingVolumes の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<long> ImageTotalBytes { get; }

	/// <summary>
	/// BindingVolumes 全件を対象としたヌケ巻の巻番号（昇順）を取得します。
	/// BindingVolumes の構成変更および各 BindingVolume.VolumeNumber の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<IReadOnlyList<decimal>> MissingVolumeNumbers { get; }

	/// <summary>
	/// BindingVolumes 全件を対象とした重複巻の巻番号（昇順）を取得します。
	/// BindingVolumes の構成変更および各 BindingVolume.VolumeNumber の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<IReadOnlyList<decimal>> DuplicateVolumeNumbers { get; }

	/// <summary>
	/// 次工程へ進めるかどうかを取得します。
	/// BindingVolumes に1件以上の要素が存在する場合に true になります。
	/// BindingVolumes の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<bool> CanGoNext { get; }

	/// <summary>
	/// 選択済みの巻数を「XX巻」形式のテキストで取得します。
	/// BindingVolumes の変更に追従して自動更新されます。
	/// </summary>
	public IReadOnlyBindableReactiveProperty<string> SelectedVolumeCountText { get; }

	/// <summary>
	/// 現在のBindingTargetに対応する、作品単位のWorkフォルダパスを取得または設定します。
	/// 製本セッション中の正本として機能し、初期値は string.Empty です。
	/// </summary>
	public BindableReactiveProperty<string> ExpandedSeriesFolderPath { get; }

	/// <summary>
	/// 製本前確認画面で表示する、作品単位の展開先フォルダ直下の巻フォルダ数を取得または設定します。
	/// </summary>
	public BindableReactiveProperty<int> ExpandedVolumeFolderCount { get; }

	/// <summary>
	/// 巻フォルダ名の桁数選択肢一覧を取得します。
	/// </summary>
	public IReadOnlyList<VolumeFolderDigitOption> VolumeFolderDigitOptions { get; }

	/// <summary>
	/// SplitTargetVolume の変更時に、旧巻をOFFへ戻し、新巻へデフォルトを適用します。
	/// </summary>
	private void onSplitTargetVolumeChanged(BindingVolume? newVolume)
	{
		if (this.previousSplitTargetVolume is not null)
		{
			foreach (var image in this.previousSplitTargetVolume.Images)
			{
				image.IsSpreadSplitTarget.Value = false;
			}
		}

		if (newVolume is not null)
		{
			foreach (var image in newVolume.Images)
			{
				image.ApplyDefaultSpreadSplitTarget();
			}
		}

		this.previousSplitTargetVolume = newVolume;

		if (newVolume is null)
		{
			this.disposeSplitVolumes();
			this.SplitTrimHorizontalMaximum.Value = 0;
			this.SplitTrimVerticalMaximum.Value = 0;
			this.SplitOffsetMinimum.Value = 0;
			this.SplitOffsetMaximum.Value = 0;
		}
	}

	/// <summary>
	/// SplitVolumes 内の編集用 BindingVolume を Dispose し、SplitVolumes を Clear します。
	/// </summary>
	private void disposeSplitVolumes()
	{
		foreach (var volume in this.SplitVolumes)
		{
			volume.Dispose();
		}
		this.SplitVolumes.Clear();
	}

	/// <summary>
	/// <see cref="BindingStore"/> の新しいインスタンスを初期化します。
	/// </summary>
	public BindingStore()
	{
		this.BindingTarget = new BindableReactiveProperty<BindingSeries?>(null)
			.AddTo(ref this.disposableBag);
		this.BindingTargetViewModel = new BindableReactiveProperty<MangaSeriesNotifier?>(null)
			.AddTo(ref this.disposableBag);

		// 製本待ち Queue の件数と空判定を Queue から導出する
		this.QueueCount = new BindableReactiveProperty<int>(this.Queue.Count)
			.AddTo(ref this.disposableBag);
		this.IsQueueEmpty = new BindableReactiveProperty<bool>(this.Queue.Count == 0)
			.AddTo(ref this.disposableBag);
		this.Queue.ObserveCountChanged()
			.Subscribe(count =>
			{
				this.QueueCount.Value = count;
				this.IsQueueEmpty.Value = count == 0;
			})
			.AddTo(ref this.disposableBag);

		this.Materials = new ObservableList<MaterialItem>();
		this.ExpandedVolumes = new ObservableList<ExpandedVolume>();
		this.BindingVolumes = new ObservableList<BindingVolume>();
		this.SplitVolumes = new ObservableList<BindingVolume>();
		this.volumeUpdated.AddTo(ref this.disposableBag);
		this.VolumeFolderDigits = new BindableReactiveProperty<int>(2)
			.AddTo(ref this.disposableBag);
		this.ZipOutputFileName = new BindableReactiveProperty<string>(string.Empty)
			.AddTo(ref this.disposableBag);
		this.CreateZip = new BindableReactiveProperty<bool>(true)
			.AddTo(ref this.disposableBag);
		this.OpenOutputAfterCompletion = new BindableReactiveProperty<bool>(true)
			.AddTo(ref this.disposableBag);
		this.RemoveFromBindingQueueAfterCompletion = new BindableReactiveProperty<bool>(true)
			.AddTo(ref this.disposableBag);
		this.VolumeSelectionCompleted = new BindableReactiveProperty<bool>(false)
			.AddTo(ref this.disposableBag);
		this.VolumeSelectionInitialized = new BindableReactiveProperty<bool>(false)
			.AddTo(ref this.disposableBag);
		this.HasNestedArchive = new BindableReactiveProperty<bool>(false)
			.AddTo(ref this.disposableBag);
		this.SplitTargetVolume = new BindableReactiveProperty<BindingVolume?>(null)
			.AddTo(ref this.disposableBag);
		this.SplitTrimHorizontalMaximum = new BindableReactiveProperty<int>(0)
			.AddTo(ref this.disposableBag);
		this.SplitTrimVerticalMaximum = new BindableReactiveProperty<int>(0)
			.AddTo(ref this.disposableBag);
		this.SplitOffsetMinimum = new BindableReactiveProperty<int>(0)
			.AddTo(ref this.disposableBag);
		this.SplitOffsetMaximum = new BindableReactiveProperty<int>(0)
			.AddTo(ref this.disposableBag);
		this.SplitTargetVolume.Subscribe(this.onSplitTargetVolumeChanged)
			.AddTo(ref this.disposableBag);

		// 素材サマリ
		this.materialFolderCount = new BindableReactiveProperty<int>(0)
			.AddTo(ref this.disposableBag);
		this.materialArchiveCount = new BindableReactiveProperty<int>(0)
			.AddTo(ref this.disposableBag);
		this.materialArchiveTotalBytes = new BindableReactiveProperty<long>(0)
			.AddTo(ref this.disposableBag);
		this.materialEpubCount = new BindableReactiveProperty<int>(0)
			.AddTo(ref this.disposableBag);

		this.MaterialFolderCount = this.materialFolderCount;
		this.MaterialArchiveCount = this.materialArchiveCount;
		this.MaterialArchiveTotalBytes = this.materialArchiveTotalBytes;
		this.MaterialEpubCount = this.materialEpubCount;

		// 素材総数を CombineLatest で導出
		this.MaterialTotalCount = Observable.CombineLatest(
			this.materialFolderCount,
			this.materialArchiveCount,
			this.materialEpubCount,
			(folder, archive, epub) => folder + archive + epub)
			.ToReadOnlyBindableReactiveProperty(0)
			.AddTo(ref this.disposableBag);
		// Materials の CollectionChanged を購読して派生状態を自動更新
		// 新規 Root が追加される際にも、その Children の変更を購読設定
		this.Materials.CollectionChanged += this.onMaterialsCollectionChanged;

		// 初期段階で既に存在する Root の Children も購読
		foreach (var root in this.Materials)
		{
			root.Children.CollectionChanged += this.onRootChildrenCollectionChanged;
			this.subscribedRoots.Add(root);
		}

		// 選択済み巻の合計画像サイズ派生状態を初期化（private フィールド経由）
		this.selectedVolumeTotalImageBytes = new BindableReactiveProperty<long>(0)
			.AddTo(ref this.disposableBag);
		this.SelectedVolumeTotalImageBytes = this.selectedVolumeTotalImageBytes;

		// BindingVolumes の CollectionChanged を購読して自動更新
		this.BindingVolumes.CollectionChanged += this.onBindingVolumesCollectionChangedForSize;

		this.ImageTotalBytes = this.BindingVolumes
			.ObserveChanged()
			.Select(_ => Unit.Default)
			.Prepend(Unit.Default)
			.Select(_ => this.BindingVolumes.Count == 0
				? Observable.Return(0L)
				: Observable.CombineLatest(
					this.BindingVolumes.Select(
						volume => Observable.CombineLatest(
							volume.IsBinding.AsObservable(),
							volume.ImageTotalBytes.AsObservable(),
							(isBinding, bytes) => isBinding ? bytes : 0L)))
					.Select(sizes => sizes.Sum()))
			.Switch()
			.ToReadOnlyBindableReactiveProperty(0L)
			.AddTo(ref this.disposableBag);

		// BindingVolumes 全件の巻番号を保持する共通の派生状態（構成変更時は Switch で購読を切り替える）
		var selectedVolumeNumbers = this.BindingVolumes
			.ObserveChanged()
			.Select(_ => Unit.Default)
			.Prepend(Unit.Default)
			.Select(_ => this.BindingVolumes.Count == 0
				? Observable.Return<IReadOnlyList<decimal?>>(Array.Empty<decimal?>())
				: Observable.CombineLatest(
					this.BindingVolumes.Select(
						volume => volume.VolumeNumber.AsObservable()))
					.Select(numbers => (IReadOnlyList<decimal?>)numbers))
			.Switch()
			.ToReadOnlyBindableReactiveProperty<IReadOnlyList<decimal?>>(Array.Empty<decimal?>())
			.AddTo(ref this.disposableBag);

		this.MissingVolumeNumbers = selectedVolumeNumbers
			.AsObservable()
			.Select(numbers => VolumeNumberHelper.GetMissingVolumeNumbers(numbers))
			.ToReadOnlyBindableReactiveProperty(
				(IReadOnlyList<decimal>)Array.Empty<decimal>())
			.AddTo(ref this.disposableBag);

		this.DuplicateVolumeNumbers = selectedVolumeNumbers
			.AsObservable()
			.Select(numbers => VolumeNumberHelper.GetDuplicateVolumeNumbers(numbers))
			.ToReadOnlyBindableReactiveProperty(
				(IReadOnlyList<decimal>)Array.Empty<decimal>())
			.AddTo(ref this.disposableBag);

		// 次へ進めるかどうかの派生状態を初期化（private フィールド経由）
		this.canGoNext = new BindableReactiveProperty<bool>(false)
			.AddTo(ref this.disposableBag);
		this.CanGoNext = this.canGoNext;

		// BindingVolumes 内の各 BindingVolume の VolumeNumber 変更を監視
		this.BindingVolumes.CollectionChanged += this.onBindingVolumesCollectionChangedForVolumeNumber;

		// BindingVolumes の Count 変化で CanGoNext を自動更新
		this.BindingVolumes.CollectionChanged += this.onBindingVolumesCollectionChangedForCanGoNext;

		// 選択済み巻数テキスト派生状態を初期化（private フィールド経由）
		this.selectedVolumeCountText = new BindableReactiveProperty<string>("0巻")
			.AddTo(ref this.disposableBag);
		this.SelectedVolumeCountText = this.selectedVolumeCountText;

		// BindingVolumes の Count 変化で SelectedVolumeCountText を自動更新
		this.BindingVolumes.CollectionChanged += this.onBindingVolumesCollectionChangedForCountText;

		this.ExpandedSeriesFolderPath = new BindableReactiveProperty<string>(string.Empty)
			.AddTo(ref this.disposableBag);

		this.ExpandedVolumeFolderCount = new BindableReactiveProperty<int>(0)
			.AddTo(ref this.disposableBag);

		this.VolumeFolderDigitOptions = new[]
		{
			new VolumeFolderDigitOption(1, "1桁", "（例：1巻）"),
			new VolumeFolderDigitOption(2, "2桁", "（例：01巻）"),
			new VolumeFolderDigitOption(3, "3桁", "（例：001巻）"),
		}.AsReadOnly();

		// BindingTarget の変更を購読し、変更されたら現在のセッション状態を初期化
		// Skip(1) で構築時の初期値通知を無視して、その後の変更だけを捕捉
		this.BindingTarget
			.Skip(1)
			.Subscribe(_ => this.clearCurrentBindingSession())
			.AddTo(ref this.disposableBag);

		// BindingTarget の解除に連動して共有 VM 参照をクリア（共有 VM 自体は Dispose しない）
		this.BindingTarget
			.Skip(1)
			.Where(target => target is null)
			.Subscribe(_ => this.BindingTargetViewModel.Value = null)
			.AddTo(ref this.disposableBag);
	}

	/// <summary>
	/// Materials から素材サマリ統計を計算し、派生状態を更新します。
	/// Root.Children 直下のみを集計対象とします。
	/// </summary>
	private void updateMaterialSummary()
	{
		// Root直下の子要素を集計
		var rootChildren = this.Materials.SelectMany(root => root.Children).ToList();

		var folderCount = rootChildren.Count(item => item.ItemType == MaterialItemType.Folder);
		var archiveCount = rootChildren.Count(item => item.ItemType == MaterialItemType.Archive);
		var epubCount = rootChildren.Count(item => item.ItemType == MaterialItemType.Epub);
		var archiveTotalBytes = rootChildren
			.Where(item => item.ItemType == MaterialItemType.Archive)
			.Sum(item => item.FileSizeBytes);

		this.materialFolderCount.Value = folderCount;
		this.materialArchiveCount.Value = archiveCount;
		this.materialEpubCount.Value = epubCount;
		this.materialArchiveTotalBytes.Value = archiveTotalBytes;
	}

	/// <summary>

	/// <summary>
	/// Materials の CollectionChanged イベントハンドラ。
	/// Root の追加・削除に応じて Children の購読状態を同期し、サマリを更新します。
	/// </summary>
	private void onMaterialsCollectionChanged(in NotifyCollectionChangedEventArgs<MaterialItem> e)
	{
		switch (e.Action)
		{
			case System.Collections.Specialized.NotifyCollectionChangedAction.Add:
				// Root が追加された場合、その Children.CollectionChanged を購読
				if (e.IsSingleItem)
				{
					if (e.NewItem != null)
					{
						e.NewItem.Children.CollectionChanged += this.onRootChildrenCollectionChanged;
						this.subscribedRoots.Add(e.NewItem);
					}
				}
				else
				{
					foreach (MaterialItem newRoot in e.NewItems)
					{
						newRoot.Children.CollectionChanged += this.onRootChildrenCollectionChanged;
						this.subscribedRoots.Add(newRoot);
					}
				}
				break;

			case System.Collections.Specialized.NotifyCollectionChangedAction.Remove:
				// Root が削除された場合、その Children.CollectionChanged の購読を解除
				if (e.IsSingleItem)
				{
					if (e.OldItem != null)
					{
						e.OldItem.Children.CollectionChanged -= this.onRootChildrenCollectionChanged;
						this.subscribedRoots.Remove(e.OldItem);
					}
				}
				else
				{
					foreach (MaterialItem oldRoot in e.OldItems)
					{
						oldRoot.Children.CollectionChanged -= this.onRootChildrenCollectionChanged;
						this.subscribedRoots.Remove(oldRoot);
					}
				}
				break;

			case System.Collections.Specialized.NotifyCollectionChangedAction.Reset:
				// Clear() 時は全 Root の購読を解除
				foreach (var root in this.subscribedRoots)
				{
					root.Children.CollectionChanged -= this.onRootChildrenCollectionChanged;
				}
				this.subscribedRoots.Clear();
				break;
		}

		// サマリを更新（Add/Remove/Reset 共通）
		this.updateMaterialSummary();
	}

	/// <summary>
	/// Root の Children の CollectionChanged イベントハンドラ。
	/// 素材サマリを更新します。
	/// </summary>
	private void onRootChildrenCollectionChanged(in NotifyCollectionChangedEventArgs<MaterialItem> e)
	{
		// サマリを更新
		this.updateMaterialSummary();
	}

	/// <summary>
	/// BindingVolumes の CollectionChanged イベントハンドラ。
	/// 各 BindingVolume の Material 変更購読を追加・削除に同期し、選択済み巻の合計画像サイズを更新します。
	/// </summary>
	private void onBindingVolumesCollectionChangedForSize(in NotifyCollectionChangedEventArgs<BindingVolume> e)
	{
		switch (e.Action)
		{
			case System.Collections.Specialized.NotifyCollectionChangedAction.Add:
				foreach (BindingVolume added in e.IsSingleItem ? new[] { e.NewItem } : e.NewItems.ToArray())
				{
					this.subscribeMaterial(added);
				}
				break;

			case System.Collections.Specialized.NotifyCollectionChangedAction.Remove:
				foreach (BindingVolume removed in e.IsSingleItem ? new[] { e.OldItem } : e.OldItems.ToArray())
				{
					this.unsubscribeMaterial(removed);
				}
				break;

			case System.Collections.Specialized.NotifyCollectionChangedAction.Replace:
				foreach (BindingVolume removed in e.IsSingleItem ? new[] { e.OldItem } : e.OldItems.ToArray())
				{
					this.unsubscribeMaterial(removed);
				}
				foreach (BindingVolume added in e.IsSingleItem ? new[] { e.NewItem } : e.NewItems.ToArray())
				{
					this.subscribeMaterial(added);
				}
				break;

			case System.Collections.Specialized.NotifyCollectionChangedAction.Reset:
				this.disposeAllMaterialSubscriptions();
				foreach (var volume in this.BindingVolumes)
				{
					this.subscribeMaterial(volume);
				}
				break;
		}

		this.recalculateSelectedVolumeTotalImageBytes();
	}

	/// <summary>
	/// 選択済み巻の合計画像サイズを、各 BindingVolume の現在の Material から再計算します。
	/// </summary>
	private void recalculateSelectedVolumeTotalImageBytes()
	{
		var totalBytes = this.BindingVolumes
			.Sum(volume => volume.Material.TotalImageBytes);
		this.selectedVolumeTotalImageBytes.Value = totalBytes;
	}

	/// <summary>
	/// BindingVolume の Material 変更を購読します。購読開始時の現在値通知は無視します。
	/// </summary>
	private void subscribeMaterial(BindingVolume volume)
	{
		if (this.materialSubscriptions.ContainsKey(volume))
		{
			return;
		}

		this.materialSubscriptions[volume] = volume.CurrentMaterial
			.AsObservable()
			.Skip(1)
			.Subscribe(_ => this.recalculateSelectedVolumeTotalImageBytes());
	}

	/// <summary>
	/// BindingVolume の Material 変更購読を解除します。
	/// </summary>
	private void unsubscribeMaterial(BindingVolume volume)
	{
		if (this.materialSubscriptions.Remove(volume, out var subscription))
		{
			subscription.Dispose();
		}
	}

	/// <summary>
	/// 全 BindingVolume の Material 変更購読を解除します。
	/// </summary>
	private void disposeAllMaterialSubscriptions()
	{
		foreach (var subscription in this.materialSubscriptions.Values)
		{
			subscription.Dispose();
		}
		this.materialSubscriptions.Clear();
	}

	/// <summary>
	/// BindingVolume を VolumeNumber の昇順（null 末尾）で、既存の並びを保ったまま1件だけ挿入します。
	/// </summary>
	/// <param name="bindingVolume">挿入対象の BindingVolume。</param>
	public void InsertBindingVolumeInOrder(BindingVolume bindingVolume)
	{
		var insertIndex = this.findInsertIndex(bindingVolume.VolumeNumber.Value, -1);
		this.BindingVolumes.Insert(insertIndex, bindingVolume);
	}

	/// <summary>
	/// 指定位置を除いた BindingVolumes に対する、VolumeNumber 順の挿入位置を返します。
	/// </summary>
	private int findInsertIndex(decimal? targetVolumeNumber, int ignoreIndex)
	{
		var position = 0;
		for (int i = 0; i < this.BindingVolumes.Count; i++)
		{
			if (i == ignoreIndex)
			{
				continue;
			}

			var existingVolumeNumber = this.BindingVolumes[i].VolumeNumber.Value;

			if (targetVolumeNumber is null)
			{
				if (existingVolumeNumber is null)
				{
					return position;
				}
			}
			else if (existingVolumeNumber is null || targetVolumeNumber < existingVolumeNumber)
			{
				return position;
			}

			position++;
		}

		return position;
	}

	/// <summary>
	/// VolumeNumber が変更された BindingVolume 1件だけを再配置します。
	/// </summary>
	private void repositionBindingVolume(BindingVolume volume)
	{
		var currentIndex = this.BindingVolumes.IndexOf(volume);
		if (currentIndex < 0)
		{
			return;
		}

		var newIndex = this.findInsertIndex(volume.VolumeNumber.Value, currentIndex);
		if (newIndex == currentIndex)
		{
			return;
		}

		this.BindingVolumes.RemoveAt(currentIndex);
		this.BindingVolumes.Insert(newIndex, volume);
	}

	private void subscribeVolumeNumber(BindingVolume volume)
	{
		if (this.volumeNumberSubscriptions.ContainsKey(volume))
		{
			return;
		}

		// Skip(1) で購読開始時の現在値通知を無視し、実際の変更のみ再配置の契機とする
		this.volumeNumberSubscriptions[volume] = volume.VolumeNumber
			.Skip(1)
			.Subscribe(_ =>
			{
				// 巻番号の実変更により、完了済みの後工程結果は再利用できない
				this.VolumeSelectionCompleted.Value = false;
				this.repositionBindingVolume(volume);
			});
	}

	private void unsubscribeVolumeNumber(BindingVolume volume)
	{
		if (this.volumeNumberSubscriptions.Remove(volume, out var subscription))
		{
			subscription.Dispose();
		}
	}

	private void disposeAllVolumeNumberSubscriptions()
	{
		foreach (var subscription in this.volumeNumberSubscriptions.Values)
		{
			subscription.Dispose();
		}
		this.volumeNumberSubscriptions.Clear();
	}

	/// <summary>
	/// BindingVolumes の CollectionChanged イベントハンドラ。VolumeNumber の購読を追加・削除に同期します。
	/// </summary>
	private void onBindingVolumesCollectionChangedForVolumeNumber(in NotifyCollectionChangedEventArgs<BindingVolume> e)
	{
		switch (e.Action)
		{
			case System.Collections.Specialized.NotifyCollectionChangedAction.Add:
				foreach (BindingVolume added in e.IsSingleItem ? new[] { e.NewItem } : e.NewItems.ToArray())
				{
					this.subscribeVolumeNumber(added);
				}
				break;

			case System.Collections.Specialized.NotifyCollectionChangedAction.Remove:
				foreach (BindingVolume removed in e.IsSingleItem ? new[] { e.OldItem } : e.OldItems.ToArray())
				{
					this.unsubscribeVolumeNumber(removed);
				}
				break;

			case System.Collections.Specialized.NotifyCollectionChangedAction.Replace:
				foreach (BindingVolume removed in e.IsSingleItem ? new[] { e.OldItem } : e.OldItems.ToArray())
				{
					this.unsubscribeVolumeNumber(removed);
				}
				foreach (BindingVolume added in e.IsSingleItem ? new[] { e.NewItem } : e.NewItems.ToArray())
				{
					this.subscribeVolumeNumber(added);
				}
				break;

			case System.Collections.Specialized.NotifyCollectionChangedAction.Reset:
				this.disposeAllVolumeNumberSubscriptions();
				break;
		}
	}

	/// <summary>
	/// 展開済み巻を製本入力として使用するための MaterialItem を、<see cref="ExpandedVolume.CreateMaterial"/> で生成して所有します。
	/// 生成した MaterialItem はこの Store が保持し、<see cref="ReleaseExpandedMaterial"/>、製本セッション終了時、Dispose 時に破棄します。
	/// </summary>
	/// <param name="expandedVolume">生成元の展開済み巻。</param>
	/// <returns>生成された新しい MaterialItem。</returns>
	public MaterialItem CreateExpandedMaterial(ExpandedVolume expandedVolume)
	{
		ArgumentNullException.ThrowIfNull(expandedVolume);

		var material = expandedVolume.CreateMaterial();
		lock (this.ownedExpandedMaterials)
		{
			this.ownedExpandedMaterials.Add(material);
		}

		return material;
	}

	/// <summary>
	/// <see cref="CreateExpandedMaterial"/> で生成した MaterialItem を、所有リストから外して破棄します。
	/// Store が所有していない MaterialItem（元素材を含む）や、現在 BindingVolumes が参照している MaterialItem は破棄しません。
	/// 参照元の BindingVolume を BindingVolumes から除外した後に呼び出してください。
	/// </summary>
	/// <param name="material">破棄対象の MaterialItem。</param>
	/// <returns>破棄した場合は true。</returns>
	public bool ReleaseExpandedMaterial(MaterialItem material)
	{
		ArgumentNullException.ThrowIfNull(material);

		if (this.BindingVolumes.Any(volume => ReferenceEquals(volume.Material, material)))
		{
			return false;
		}

		bool removed;
		lock (this.ownedExpandedMaterials)
		{
			removed = this.ownedExpandedMaterials.Remove(material);
		}

		if (removed)
		{
			var expandedVolume = this.FindExpandedVolumeByPath(material.FullPath);
			if (expandedVolume is not null)
			{
				expandedVolume.IsChecked.Value = false;
			}

			material.Dispose();
		}

		return removed;
	}

	/// <summary>
	/// 削除される元素材（子孫を含む）を参照している <see cref="ExpandedVolume.Source"/> と、生成済み展開済み巻用 MaterialItem の
	/// <see cref="MaterialItem.Source"/> を null へ戻します。元素材を Dispose する前に呼び出してください。
	/// 参照を解除するだけで、元素材は破棄しません。
	/// </summary>
	/// <param name="deletedMaterial">削除される元素材。</param>
	public void ClearSourceReferences(MaterialItem deletedMaterial)
	{
		ArgumentNullException.ThrowIfNull(deletedMaterial);

		foreach (var expandedVolume in this.ExpandedVolumes)
		{
			if (expandedVolume.Source is not null && isSameOrDescendant(deletedMaterial, expandedVolume.Source))
			{
				expandedVolume.Source = null;
			}
		}

		MaterialItem[] materials;
		lock (this.ownedExpandedMaterials)
		{
			materials = this.ownedExpandedMaterials.ToArray();
		}

		foreach (var material in materials)
		{
			if (material.Source is not null && isSameOrDescendant(deletedMaterial, material.Source))
			{
				material.Source = null;
			}
		}
	}

	/// <summary>
	/// <paramref name="target"/> が <paramref name="root"/> 自身、またはその子孫であるかを参照比較で判定します。
	/// </summary>
	private static bool isSameOrDescendant(MaterialItem root, MaterialItem target)
		=> ReferenceEquals(root, target)
			|| root.Children.Any(child => isSameOrDescendant(child, target));

	/// <summary>
	/// 元素材由来の BindingVolume の入力を、展開完了後の展開済み巻へ切り替えます。
	/// BindingVolume・BindingImage のインスタンスは維持し、元素材は破棄しません。
	/// <list type="number">
	/// <item>切り替え前の元素材を <see cref="ExpandedVolume.Source"/> へ設定する</item>
	/// <item>展開済み巻から MaterialItem を生成して BindingVolume.Material へ設定する</item>
	/// <item>元素材の IsChecked を false、展開済み側の選択状態を true にする</item>
	/// <item>切り替えが完了した元素材の HasBeenUsedForExpansion を true にする（以後 false へは戻さない）</item>
	/// </list>
	/// </summary>
	/// <param name="bindingVolume">切り替え対象の BindingVolume。BindingVolumes に含まれている必要があります。</param>
	/// <param name="expandedVolume">切り替え先の展開済み巻。ExpandedVolumes に登録済みである必要があります。</param>
	/// <exception cref="InvalidOperationException">対象が未登録、または既に展開済み巻由来の場合。</exception>
	public void SwitchToExpandedVolume(BindingVolume bindingVolume, ExpandedVolume expandedVolume)
	{
		ArgumentNullException.ThrowIfNull(bindingVolume);
		ArgumentNullException.ThrowIfNull(expandedVolume);

		if (!this.BindingVolumes.Contains(bindingVolume))
		{
			throw new InvalidOperationException("切り替え対象の BindingVolume が BindingVolumes に存在しません。");
		}

		if (!this.ExpandedVolumes.Contains(expandedVolume))
		{
			throw new InvalidOperationException("切り替え先の ExpandedVolume が ExpandedVolumes に登録されていません。");
		}

		var sourceMaterial = bindingVolume.Material;
		if (sourceMaterial.Type == MaterialSourceType.ExpandedFolder)
		{
			throw new InvalidOperationException("既に展開済み巻由来の BindingVolume は切り替えできません。");
		}

		expandedVolume.Source = sourceMaterial;
		var expandedMaterial = this.CreateExpandedMaterial(expandedVolume);
		expandedMaterial.IsChecked.Value = true;
		expandedVolume.IsChecked.Value = true;

		bindingVolume.SetMaterial(expandedMaterial);
		sourceMaterial.IsChecked.Value = false;
		sourceMaterial.HasBeenUsedForExpansion.Value = true;
	}

	/// <summary>
	/// ExpandedVolumes に、すでに同じフルパスの展開済み巻があればフォルダ状態を更新して再利用し、なければ巻番号順の位置へ登録します。
	/// パスの比較は OrdinalIgnoreCase で行います。
	/// </summary>
	/// <param name="name">展開先巻フォルダ名。</param>
	/// <param name="fullPath">実フォルダのフルパス。</param>
	/// <param name="volumeNumber">フォルダ名から取得した巻番号。</param>
	/// <param name="fileCount">対応画像ファイル数。</param>
	/// <param name="totalImageBytes">対応画像の合計サイズ（バイト）。</param>
	/// <returns>登録されている ExpandedVolume。</returns>
	public ExpandedVolume AddOrUpdateExpandedVolume(
		string name,
		string fullPath,
		decimal volumeNumber,
		int fileCount,
		long totalImageBytes)
	{
		var registered = this.FindExpandedVolumeByPath(fullPath);
		if (registered is not null)
		{
			registered.UpdateFolderState(fileCount, totalImageBytes);
			return registered;
		}

		var index = 0;
		while (index < this.ExpandedVolumes.Count
			&& this.ExpandedVolumes[index].VolumeNumber <= volumeNumber)
		{
			index++;
		}

		var added = new ExpandedVolume(name, fullPath, volumeNumber, fileCount, totalImageBytes);
		this.ExpandedVolumes.Insert(index, added);
		return added;
	}

	/// <summary>
	/// フルパスを OrdinalIgnoreCase で比較して、ExpandedVolumes から展開済み巻を検索します。
	/// </summary>
	/// <param name="fullPath">検索する実フォルダのフルパス。</param>
	/// <returns>見つかった ExpandedVolume、見つからない場合は null。</returns>
	public ExpandedVolume? FindExpandedVolumeByPath(string fullPath)
		=> this.ExpandedVolumes
			.FirstOrDefault(v => string.Equals(v.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// 生成済みの展開済み巻用 MaterialItem をすべて破棄し、所有リストを空にします。
	/// ExpandedVolume.Source や MaterialItem.Source が参照する元素材は破棄しません。
	/// </summary>
	private void disposeOwnedExpandedMaterials()
	{
		MaterialItem[] materials;
		lock (this.ownedExpandedMaterials)
		{
			materials = this.ownedExpandedMaterials.ToArray();
			this.ownedExpandedMaterials.Clear();
		}

		foreach (var material in materials)
		{
			material.Dispose();
		}
	}

	/// <summary>
	/// ExpandedVolumes の各 ExpandedVolume を破棄し、一覧を空にします。
	/// ExpandedVolume.Source が参照する元素材は破棄しません。
	/// </summary>
	private void disposeExpandedVolumes()
	{
		foreach (var expandedVolume in this.ExpandedVolumes)
		{
			expandedVolume.Dispose();
		}
		this.ExpandedVolumes.Clear();
	}

	/// <summary>
	/// BindingVolumes の CollectionChanged イベントハンドラ。CanGoNext を更新します。
	/// </summary>
	private void onBindingVolumesCollectionChangedForCanGoNext(in NotifyCollectionChangedEventArgs<BindingVolume> e)
	{
		this.canGoNext.Value = this.BindingVolumes.Count > 0;
	}

	/// <summary>
	/// BindingVolumes の CollectionChanged イベントハンドラ。SelectedVolumeCountText を更新します。
	/// </summary>
	private void onBindingVolumesCollectionChangedForCountText(in NotifyCollectionChangedEventArgs<BindingVolume> e)
	{
		var count = this.BindingVolumes.Count;
		this.selectedVolumeCountText.Value = $"{count}巻";
	}

	/// <summary>
	/// 製本待ちへ作品を追加します。
	/// 同一 SeriesId は重複登録しません。
	/// </summary>
	/// <param name="item">追加する製本待ち作品。</param>
	public void AddToQueue(BindingSeries item)
	{
		if (this.ContainsInQueue(item.Series.SeriesId))
			return;

		this.Queue.Add(item);
	}

	/// <summary>
	/// 指定した SeriesId の作品を製本待ちから削除します。
	/// 製本待ちに存在しない場合は何もしません。
	/// </summary>
	/// <param name="seriesId">削除対象の SeriesId。</param>
	public void RemoveFromQueue(long seriesId)
	{
		var target = this.Queue.FirstOrDefault(x => x.Series.SeriesId == seriesId);
		if (target is not null)
			this.Queue.Remove(target);
	}

	/// <summary>
	/// 指定した SeriesId が製本待ちに含まれているか判定します。
	/// </summary>
	/// <param name="seriesId">判定する SeriesId。</param>
	/// <returns>含まれている場合 <see langword="true"/>。</returns>
	public bool ContainsInQueue(long seriesId)
		=> this.Queue.Any(x => x.Series.SeriesId == seriesId);

	/// <summary>
	/// 製本待ちを指定した一覧で一括置換します。
	/// </summary>
	/// <param name="items">新しい製本待ち一覧。</param>
	public void ReplaceQueue(IEnumerable<BindingSeries> items)
	{
		this.Queue.Clear();
		this.Queue.AddRange(items);
	}

	/// <summary>製本待ちを全件クリアします。</summary>
	public void ClearQueue()
		=> this.Queue.Clear();

	/// <summary>
	/// 製本セッション固有の状態を初期値へ戻します。
	/// BindingTarget 自身は変更しません。
	/// 製本待ち <see cref="Queue"/> は初期化しません。
	/// </summary>
	private void clearCurrentBindingSession()
	{
		// 編集用 Clone の終了（SplitVolumes は購読により破棄される）
		this.SplitTargetVolume.Value = null;

		// BindingVolumes が Materials と生成済み展開済み巻用 MaterialItem を参照しているため、先に BindingVolumes を破棄
		foreach (var volume in this.BindingVolumes)
		{
			volume.Dispose();
		}
		this.BindingVolumes.Clear();

		// 次に Materials（元素材）、生成済み展開済み巻用 MaterialItem、ExpandedVolumes の順で破棄
		foreach (var material in this.Materials)
		{
			material.Dispose();
		}
		this.Materials.Clear();
		this.disposeOwnedExpandedMaterials();
		this.disposeExpandedVolumes();

		// セッション固有の mutable 状態をリセット
		this.ExpandedSeriesFolderPath.Value = string.Empty;
		this.ExpandedVolumeFolderCount.Value = 0;
		this.VolumeFolderDigits.Value = 2;
		this.ZipOutputFileName.Value = string.Empty;
		this.CreateZip.Value = true;
		this.OpenOutputAfterCompletion.Value = true;
		this.RemoveFromBindingQueueAfterCompletion.Value = true;
		this.VolumeSelectionCompleted.Value = false;
		this.VolumeSelectionInitialized.Value = false;
		this.HasNestedArchive.Value = false;
	}

	/// <inheritdoc/>
	public void Dispose()
	{
		// イベント購読を解除
		// Materials.CollectionChanged
		this.Materials.CollectionChanged -= this.onMaterialsCollectionChanged;

		// 全 Root の Children.CollectionChanged（subscribedRoots に保持している旧 Root を含む）
		foreach (var root in this.subscribedRoots)
		{
			root.Children.CollectionChanged -= this.onRootChildrenCollectionChanged;
		}
		this.subscribedRoots.Clear();

		// BindingVolumes.CollectionChanged
		this.BindingVolumes.CollectionChanged -= this.onBindingVolumesCollectionChangedForSize;
		this.BindingVolumes.CollectionChanged -= this.onBindingVolumesCollectionChangedForCanGoNext;
		this.BindingVolumes.CollectionChanged -= this.onBindingVolumesCollectionChangedForCountText;
		this.BindingVolumes.CollectionChanged -= this.onBindingVolumesCollectionChangedForVolumeNumber;
		this.disposeAllVolumeNumberSubscriptions();
		this.disposeAllMaterialSubscriptions();

		// 所有関係に従って破棄する
		// 編集用 Clone は Material を参照するだけなので、先に破棄
		this.disposeSplitVolumes();

		// BindingVolumes が Materials と生成済み展開済み巻用 MaterialItem を参照しているため、先に BindingVolumes を破棄
		foreach (var volume in this.BindingVolumes)
		{
			volume.Dispose();
		}
		this.BindingVolumes.Clear();

		// 次に Materials（元素材）、生成済み展開済み巻用 MaterialItem、ExpandedVolumes の順で破棄
		foreach (var material in this.Materials)
		{
			material.Dispose();
		}
		this.Materials.Clear();
		this.disposeOwnedExpandedMaterials();
		this.disposeExpandedVolumes();

		// 最後に
		this.disposableBag.Dispose();
	}
}
