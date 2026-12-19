using System.Text;
using System.Text.RegularExpressions;

namespace MangaBinder.Helpers;

/// <summary>
/// 素材名から巻情報を解釈するヘルパークラスです。
/// 純粋な文字列解析のみを行います。
/// </summary>
public static partial class VolumeNumberHelper
{
	/// <summary>
	/// 素材名から巻情報を解析します。
	/// </summary>
	/// <param name="materialName">解析対象の素材名。</param>
	/// <param name="sourceType">解析元の種別。</param>
	/// <param name="title">
	/// 作品タイトル。指定した場合、タイトルに含まれる ASCII 英数字と判定できる素材名の部分を、
	/// 弱い巻番号パターンおよびローマ数字パターンの解析対象から除外します。null または空の場合は考慮しません。
	/// </param>
	/// <returns>解析結果。</returns>
	public static VolumeNumberParseResult Parse(string materialName, VolumeNumberSourceType sourceType, string? title = null)
	{
		if (string.IsNullOrWhiteSpace(materialName))
		{
			return new VolumeNumberParseResult { Kind = VolumeNumberParseKind.Unknown };
		}

		// FormKC 正規化：全角数字→半角、全角英字→半角、互換文字→標準形
		var normalized = materialName.Normalize(NormalizationForm.FormKC);

		// 先頭の数字だけを囲んだ括弧表記（素材提供元の管理番号等）を除外
		normalized = RegexLeadingBracketedNumbers().Replace(normalized, string.Empty);

		// 1. 最初に「巻ではない」表現を判定
		var notVolumeResult = tryParseNotVolume(normalized);
		if (notVolumeResult != null)
		{
			return notVolumeResult;
		}

		// 2. 日付を除外
		var withoutDates = RemoveDatePatterns(normalized);

		// 3. Range パターンを先に評価（v01-08 を v01 と誤認しないため）
		var rangeResult = tryParseRange(withoutDates);
		if (rangeResult != null)
		{
			return rangeResult;
		}

		// 4. 明示的な単巻パターンを評価
		var singleResult = tryParseSingle(withoutDates);
		if (singleResult != null)
		{
			return singleResult;
		}

		// タイトル由来の ASCII 英数字を、曖昧な巻番号解析の対象から除外
		var withoutTitleTokens = excludeTitleAsciiTokens(withoutDates, title);

		// 5. SourceType別の弱いパターンを評価
		var weakResult = tryParseWeakPattern(withoutTitleTokens, sourceType);
		if (weakResult != null)
		{
			return weakResult;
		}

		// 6. ローマ数字パターンを評価
		var romanResult = tryParseRomanNumeral(withoutTitleTokens);
		if (romanResult != null)
		{
			return romanResult;
		}

		// 7. パターンに該当しなかった
		return new VolumeNumberParseResult { Kind = VolumeNumberParseKind.Unknown };
	}

	/// <summary>
	/// 作品タイトルに含まれる ASCII 英数字と判定できる素材名の部分を、同じ長さの空白に置き換えます。
	/// タイトル内の各 ASCII 英数字の連続部分を 1 候補とし、素材名の先頭側から、
	/// 候補ごとに 1 箇所だけ置き換えます。ASCII 英字の大文字・小文字は区別しません。
	/// 置き換えた部分は空白になるため、前後の文字や数字が連結されることはありません。
	/// </summary>
	/// <param name="normalized">FormKC 正規化済みの素材名。</param>
	/// <param name="title">作品タイトル。</param>
	/// <returns>タイトル由来の部分を空白に置き換えた素材名。該当がない場合は元の文字列。</returns>
	private static string excludeTitleAsciiTokens(string normalized, string? title)
	{
		if (string.IsNullOrWhiteSpace(title))
		{
			return normalized;
		}

		// 長い候補を先に割り当て、短い候補が長い候補の一部を先取りしないようにする
		var tokens = RegexAsciiAlphanumeric().Matches(title.Normalize(NormalizationForm.FormKC))
			.Select(m => m.Value)
			.OrderByDescending(t => t.Length)
			.ToList();

		var claimedRanges = new List<(int Start, int End)>();
		foreach (var token in tokens)
		{
			var start = findTitleTokenOccurrence(normalized, token, claimedRanges);
			if (start >= 0)
			{
				claimedRanges.Add((start, start + token.Length));
			}
		}

		if (claimedRanges.Count == 0)
		{
			return normalized;
		}

		var builder = new StringBuilder(normalized);
		foreach (var (start, end) in claimedRanges)
		{
			for (var i = start; i < end; i++)
			{
				builder[i] = ' ';
			}
		}

		return builder.ToString();
	}

	/// <summary>
	/// 素材名の中から、タイトル由来の候補と判定できる最初の出現位置を取得します。
	/// 既に他の候補に割り当て済みの範囲と重なる出現は対象外です。
	/// 候補の前後に同じ種類（英字同士または数字同士）の ASCII 文字が続く場合は、
	/// 英単語や複数桁の数字の一部とみなして対象外とします。
	/// </summary>
	/// <param name="normalized">FormKC 正規化済みの素材名。</param>
	/// <param name="token">タイトル由来の ASCII 英数字の候補。</param>
	/// <param name="claimedRanges">割り当て済みの範囲（開始位置と終了位置）。</param>
	/// <returns>出現位置。見つからない場合は -1。</returns>
	private static int findTitleTokenOccurrence(string normalized, string token, List<(int Start, int End)> claimedRanges)
	{
		var searchFrom = 0;
		while (searchFrom <= normalized.Length - token.Length)
		{
			var index = normalized.IndexOf(token, searchFrom, StringComparison.OrdinalIgnoreCase);
			if (index < 0)
			{
				return -1;
			}

			var end = index + token.Length;
			var isBoundaryValid =
				(index == 0 || !isSameAsciiKind(normalized[index - 1], token[0])) &&
				(end == normalized.Length || !isSameAsciiKind(normalized[end], token[^1]));
			var isOverlapped = claimedRanges.Any(r => index < r.End && r.Start < end);

			if (isBoundaryValid && !isOverlapped)
			{
				return index;
			}

			searchFrom = index + 1;
		}

		return -1;
	}

	/// <summary>
	/// 2 つの文字が、ともに ASCII 英字、またはともに ASCII 数字であるかを判定します。
	/// </summary>
	private static bool isSameAsciiKind(char a, char b)
		=> (char.IsAsciiLetter(a) && char.IsAsciiLetter(b)) || (char.IsAsciiDigit(a) && char.IsAsciiDigit(b));

	/// <summary>
	/// 「巻ではない」表現を判定します。
	/// </summary>
	private static VolumeNumberParseResult? tryParseNotVolume(string normalized)
	{
		// Chapter / Chap / 話 の除外パターン
		if (RegexNotVolume().IsMatch(normalized))
		{
			return new VolumeNumberParseResult { Kind = VolumeNumberParseKind.NotVolume, MatchedPattern = "NotVolume" };
		}

		return null;
	}

	/// <summary>
	/// Range パターン（v01-08 等）を解析します。
	/// </summary>
	private static VolumeNumberParseResult? tryParseRange(string normalized)
	{
		// 全26巻 パターン（1～26を表す情報として Range として扱う）
		var completeMatch = RegexCompleteVolume().Match(normalized);
		if (completeMatch.Success)
		{
			var numStr = completeMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var endNum))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Range,
					RangeStart = 1,
					RangeEnd = endNum,
					MatchedPattern = "CompleteVolume",
				};
			}
		}

		// vl 01-07 パターン（vl プレフィックス + 範囲）
		var vlMatch = RegexVlRange().Match(normalized);
		if (vlMatch.Success)
		{
			var startStr = vlMatch.Groups["start"].Value.Replace('_', '.');
			var endStr = vlMatch.Groups["end"].Value.Replace('_', '.');

			if (TryParseVolumeNumber(startStr, out var startNum) &&
				TryParseVolumeNumber(endStr, out var endNum))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Range,
					RangeStart = startNum,
					RangeEnd = endNum,
					MatchedPattern = "VlRange",
				};
			}
		}

		// vol パターンの lose バージョン (vol -01-03) 対応
		var volLooseMatch = RegexVolRangeLoose().Match(normalized);
		if (volLooseMatch.Success)
		{
			var startStr = volLooseMatch.Groups["start"].Value.Replace('_', '.');
			var endStr = volLooseMatch.Groups["end"].Value.Replace('_', '.');

			if (TryParseVolumeNumber(startStr, out var startNum) &&
				TryParseVolumeNumber(endStr, out var endNum))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Range,
					RangeStart = startNum,
					RangeEnd = endNum,
					MatchedPattern = "VolRangeLoose",
				};
			}
		}

		// v01-08 / v01-08b / vol01-06 / vol 01-06 / vol.01-06 パターン
		var match = RegexVolumeRange().Match(normalized);
		if (match.Success)
		{
			var startStr = match.Groups["start"].Value.Replace('_', '.');
			var endStr = match.Groups["end"].Value.Replace('_', '.');

			if (TryParseVolumeNumber(startStr, out var startNum) &&
				TryParseVolumeNumber(endStr, out var endNum))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Range,
					RangeStart = startNum,
					RangeEnd = endNum,
					MatchedPattern = "VolumeRange",
				};
			}
		}

		return null;
	}

	/// <summary>
	/// 明示的な単巻パターンを解析します。
	/// </summary>
	private static VolumeNumberParseResult? tryParseSingle(string normalized)
	{
		// 日本語パターン：第01巻 / 第1巻 / 第1.5巻 / 01巻 / 1巻 / 1.5巻 / 0巻
		var jpMatch = RegexJapaneseVolume().Match(normalized);
		if (jpMatch.Success)
		{
			var numStr = jpMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "JapaneseVolume",
				};
			}
		}

		// vol パターン：vol01 / vol.01 / vol 01 / vol.1 / vol1.5
		var volMatch = RegexVolPattern().Match(normalized);
		if (volMatch.Success)
		{
			var numStr = volMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "VolPattern",
				};
			}
		}

		// v パターン：v01 / v1 / v1.5 / v01s / v03w（英字サフィックス対応）
		var vMatch = RegexVPattern().Match(normalized);
		if (vMatch.Success)
		{
			var numStr = vMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "VPattern",
				};
			}
		}

		// _v パターン：_v01 / _v1 / _v001
		var undeRscoreVMatch = RegexUnderscoreVPattern().Match(normalized);
		if (undeRscoreVMatch.Success)
		{
			var numStr = undeRscoreVMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "UnderscoreVPattern",
				};
			}
		}

		// 括弧パターン：(1) / (01) / (1.5) / （１） / （１.５）
		var parenMatch = RegexParenPattern().Match(normalized);
		if (parenMatch.Success)
		{
			var numStr = parenMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "ParenPattern",
				};
			}
		}

		return null;
	}

	/// <summary>
	/// ローマ数字パターンを解析します。
	/// 区切りありのパターンを先に評価し、次にタイトル直結のパターンを評価します。
	/// </summary>
	private static VolumeNumberParseResult? tryParseRomanNumeral(string normalized)
	{
		// ローマ数字パターン：I～XV（区切りあり）
		var romanMatch = RegexRomanNumeral().Match(normalized);
		if (romanMatch.Success)
		{
			var numStr = romanMatch.Groups["num"].Value;
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "RomanNumeral",
				};
			}
		}

		// ローマ数字パターン：I～XV（タイトル直結）
		var attachedRomanMatch = RegexAttachedRomanNumeral().Match(normalized);
		if (attachedRomanMatch.Success)
		{
			var numStr = attachedRomanMatch.Groups["num"].Value;
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "AttachedRomanNumeral",
				};
			}
		}

		return null;
	}

	/// <summary>
	/// 巻番号文字列を decimal に変換します。
	/// 通常の数値とローマ数字の両方に対応します。
	/// </summary>
	/// <param name="raw">巻番号の文字列表現。</param>
	/// <param name="number">変換結果。</param>
	/// <returns>変換が成功した場合は true。</returns>
	public static bool TryParseVolumeNumber(string raw, out decimal number)
	{
		if (decimal.TryParse(raw, out number))
		{
			return true;
		}

		if (RomanNumeralMap.TryGetValue(raw.ToUpperInvariant(), out var roman))
		{
			number = roman;
			return true;
		}

		return false;
	}

	/// <summary>
	/// 日付パターンを素材名から除外します。
	/// 8桁数字（YYYYMMDD）と YYYY-MM-DD 形式を除去します。
	/// </summary>
	private static string RemoveDatePatterns(string normalized)
	{
		// YYYY-MM-DD 形式を除去（例：2020-02-25）
		var withoutDash = RegexDateDashFormat().Replace(normalized, " ");

		// 8桁数字の日付を除去（例：20210625）
		var withoutEightDigits = RegexDateEightDigits().Replace(withoutDash, " ");

		return withoutEightDigits;
	}

	/// <summary>
	/// SourceType別の弱いパターンを解析します。
	/// </summary>
	private static VolumeNumberParseResult? tryParseWeakPattern(string normalized, VolumeNumberSourceType sourceType)
	{
		return sourceType switch
		{
			VolumeNumberSourceType.Folder => tryParseWeakPatternFolder(normalized),
			VolumeNumberSourceType.Epub => tryParseWeakPatternEpub(normalized),
			VolumeNumberSourceType.Archive => tryParseWeakPatternArchive(normalized),
			_ => null,
		};
	}

	/// <summary>
	/// Folder の弱いパターンを解析します（後方優先）。
	/// </summary>
	private static VolumeNumberParseResult? tryParseWeakPatternFolder(string normalized)
	{
		// Folder では後方の有効候補を優先
		// タイトル末尾付近の数字から後ろを探す

		// 末尾の区切り文字 + 数字：「MangaZip.IS_01」「Title-03」
		var separatorTrailingMatch = RegexSeparatorTrailingNumber().Match(normalized);
		if (separatorTrailingMatch.Success && isValidWeakVolumeNumber(separatorTrailingMatch.Groups["num"].Value))
		{
			if (TryParseVolumeNumber(separatorTrailingMatch.Groups["num"].Value, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "SeparatorTrailingNumber",
				};
			}
		}

		// タイトル末尾の裸数字：「3月のライオン 12」
		var trailingMatch = RegexTitleTrailingNumber().Match(normalized);
		if (trailingMatch.Success && isValidWeakVolumeNumber(trailingMatch.Groups["num"].Value))
		{
			var numStr = trailingMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "TitleTrailingNumber",
				};
			}
		}

		// コロン区切り：「タイトル：6」
		var colonMatch = RegexColonNumber().Match(normalized);
		if (colonMatch.Success && isValidWeakVolumeNumber(colonMatch.Groups["num"].Value))
		{
			var numStr = colonMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "ColonNumber",
				};
			}
		}

		// 「その N」表記
		var sonoMatch = RegexSonoNumber().Match(normalized);
		if (sonoMatch.Success && isValidWeakVolumeNumber(sonoMatch.Groups["num"].Value))
		{
			var numStr = sonoMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "SonoNumber",
				};
			}
		}

		// 残存する角括弧内の数値
		var bracketMatch = RegexBracketNumber().Match(normalized);
		if (bracketMatch.Success && isValidWeakVolumeNumber(bracketMatch.Groups["num"].Value))
		{
			var numStr = bracketMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "BracketNumber",
				};
			}
		}

		// 丸数字
		var circledMatch = RegexCircledNumber().Match(normalized);
		if (circledMatch.Success)
		{
			if (TryParseCircledNumber(circledMatch.Groups["vol"].Value, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "CircledNumber",
				};
			}
		}

		// 記号直後の巻数（! の直後）
		var exclamationMatch = RegexTitleSeparatorNumber().Match(normalized);
		if (exclamationMatch.Success && isValidWeakVolumeNumber(exclamationMatch.Groups["num"].Value))
		{
			var numStr = exclamationMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "TitleSeparatorNumber",
				};
			}
		}

		// タイトル + 空白 + 数字 + [ または (
		var titleSpaceNumberMatch = RegexTitleSpaceNumberBeforeParen().Match(normalized);
		if (titleSpaceNumberMatch.Success && isValidWeakVolumeNumber(titleSpaceNumberMatch.Groups["num"].Value))
		{
			var numStr = titleSpaceNumberMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "TitleSpaceNumberBeforeParen",
				};
			}
		}

		// 閉じ括弧・閉じ記号の直後に続く末尾巻番号：Title)9 / タイトル】9 等
		var closingBracketMatch = RegexClosingBracketTrailingNumber().Match(normalized);
		if (closingBracketMatch.Success && isValidWeakVolumeNumber(closingBracketMatch.Groups["num"].Value))
		{
			var numStr = closingBracketMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "ClosingBracketTrailingNumber",
				};
			}
		}

		// 末尾の数字 + 英字サフィックス：Gran Familia_02s / Title 05w / vol08s 等
		var trailingNumberWithSuffixMatch = RegexTrailingNumberWithSuffix().Match(normalized);
		if (trailingNumberWithSuffixMatch.Success && isValidWeakVolumeNumber(trailingNumberWithSuffixMatch.Groups["num"].Value))
		{
			var numStr = trailingNumberWithSuffixMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "TrailingNumberWithSuffix",
				};
			}
		}

		return tryParseNumberBeforeTrailingBracket(normalized);
	}

	/// <summary>
	/// 末尾の【～】直前の巻番号を解析します。
	/// </summary>
	private static VolumeNumberParseResult? tryParseNumberBeforeTrailingBracket(string normalized)
	{
		var match = RegexNumberBeforeTrailingBracket().Match(normalized);
		if (match.Success && isValidWeakVolumeNumber(match.Groups["num"].Value))
		{
			var numStr = match.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "NumberBeforeTrailingBracket",
				};
			}
		}

		return null;
	}

	/// <summary>
	/// Epub の弱いパターンを解析します（後方優先、拡張子を除去して解析）。
	/// </summary>
	private static VolumeNumberParseResult? tryParseWeakPatternEpub(string normalized)
	{
		// .epub 拡張子を除去して解析
		var withoutExtension = Regex.Replace(normalized, @"\.epub$", "", RegexOptions.IgnoreCase);

		// Folder と同様の後方優先処理
		// タイトル末尾の裸数字
		var trailingMatch = RegexTitleTrailingNumber().Match(withoutExtension);
		if (trailingMatch.Success && isValidWeakVolumeNumber(trailingMatch.Groups["num"].Value))
		{
			var numStr = trailingMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "TitleTrailingNumber",
				};
			}
		}

		// コロン区切り
		var colonMatch = RegexColonNumber().Match(withoutExtension);
		if (colonMatch.Success && isValidWeakVolumeNumber(colonMatch.Groups["num"].Value))
		{
			var numStr = colonMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "ColonNumber",
				};
			}
		}

		// 「その N」
		var sonoMatch = RegexSonoNumber().Match(withoutExtension);
		if (sonoMatch.Success && isValidWeakVolumeNumber(sonoMatch.Groups["num"].Value))
		{
			var numStr = sonoMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "SonoNumber",
				};
			}
		}

		// 括弧付き
		var bracketMatch = RegexBracketNumber().Match(withoutExtension);
		if (bracketMatch.Success && isValidWeakVolumeNumber(bracketMatch.Groups["num"].Value))
		{
			var numStr = bracketMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "BracketNumber",
				};
			}
		}

		// 丸数字
		var circledMatch = RegexCircledNumber().Match(withoutExtension);
		if (circledMatch.Success)
		{
			if (TryParseCircledNumber(circledMatch.Groups["vol"].Value, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "CircledNumber",
				};
			}
		}

		// 記号直後の巻数（! の直後）
		var exclamationMatch = RegexTitleSeparatorNumber().Match(withoutExtension);
		if (exclamationMatch.Success && isValidWeakVolumeNumber(exclamationMatch.Groups["num"].Value))
		{
			var numStr = exclamationMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "TitleSeparatorNumber",
				};
			}
		}

		// タイトル + 空白 + 数字 + [ または (
		var titleSpaceNumberMatch = RegexTitleSpaceNumberBeforeParen().Match(withoutExtension);
		if (titleSpaceNumberMatch.Success && isValidWeakVolumeNumber(titleSpaceNumberMatch.Groups["num"].Value))
		{
			var numStr = titleSpaceNumberMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "TitleSpaceNumberBeforeParen",
				};
			}
		}

		// EPUB の数字～パターン：タイトル1～サブタイトル～
		var epubWaveDashMatch = RegexEpubNumberWithWaveDash().Match(withoutExtension);
		if (epubWaveDashMatch.Success && isValidWeakVolumeNumber(epubWaveDashMatch.Groups["num"].Value))
		{
			var numStr = epubWaveDashMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "EpubNumberWithWaveDash",
				};
			}
		}

		return tryParseNumberBeforeTrailingBracket(withoutExtension);
	}

	/// <summary>
	/// Archive の弱いパターンを解析します（タイトル有無両対応）。
	/// </summary>
	private static VolumeNumberParseResult? tryParseWeakPatternArchive(string normalized)
	{
		// Archive では前方の強いパターンで確定できなければ、
		// タイトル付きでも無しでも取得できるようにする

		// 括弧内の数値
		var parenMatch = RegexParenNumber().Match(normalized);
		if (parenMatch.Success && isValidWeakVolumeNumber(parenMatch.Groups["num"].Value))
		{
			var numStr = parenMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "ParenNumber",
				};
			}
		}

		// 先頭が数字のみ（タイトルなし）
		var leadingMatch = RegexLeadingNumber().Match(normalized);
		if (leadingMatch.Success && isValidWeakVolumeNumber(leadingMatch.Groups["num"].Value))
		{
			var numStr = leadingMatch.Groups["num"].Value.Replace('_', '.');
			if (TryParseVolumeNumber(numStr, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "LeadingNumber",
				};
			}
		}

		// 丸数字
		var circledMatch = RegexCircledNumber().Match(normalized);
		if (circledMatch.Success)
		{
			if (TryParseCircledNumber(circledMatch.Groups["vol"].Value, out var number))
			{
				return new VolumeNumberParseResult
				{
					Kind = VolumeNumberParseKind.Single,
					SingleVolume = number,
					MatchedPattern = "CircledNumber",
				};
			}
		}

		return null;
	}

	/// <summary>
	/// 弱い数値候補が有効か判定します。
	/// 日付・年として誤認される値は除外します。
	/// </summary>
	private static bool isValidWeakVolumeNumber(string numStr)
	{
		if (!decimal.TryParse(numStr, out var num))
		{
			return false;
		}

		// 8桁はYYYYMMDD日付の可能性
		if (numStr.Length == 8 && num >= 10000000 && num <= 99999999)
		{
			return false;
		}

		// 1900～2099 の4桁年を除外
		if (numStr.Length == 4 && num >= 1900 && num <= 2099)
		{
			return false;
		}

		return true;
	}

	/// <summary>
	/// 丸数字 ①～⑳ を decimal に変換します。
	/// </summary>
	/// <param name="circledChar">丸数字の文字。</param>
	/// <param name="number">変換結果。</param>
	/// <returns>変換が成功した場合は true。</returns>
	private static bool TryParseCircledNumber(string circledChar, out decimal number)
	{
		number = 0;

		if (string.IsNullOrEmpty(circledChar) || circledChar.Length != 1)
		{
			return false;
		}

		// 丸数字 ①(U+2460) ～ ⑳(U+2473) を decimal に変換
		// ① = 1, ② = 2, ..., ⑳ = 20
		var charCode = (int)circledChar[0];
		if (charCode >= 0x2460 && charCode <= 0x2473)
		{
			number = charCode - 0x2460 + 1;
			return true;
		}

		return false;
	}

	// ---- ローマ数字マッピング ----

	/// <summary>ローマ数字 → decimal の変換テーブル（I～XV 対応）。</summary>
	private static readonly IReadOnlyDictionary<string, decimal> RomanNumeralMap =
		new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
		{
			["I"] = 1,
			["II"] = 2,
			["III"] = 3,
			["IV"] = 4,
			["V"] = 5,
			["VI"] = 6,
			["VII"] = 7,
			["VIII"] = 8,
			["IX"] = 9,
			["X"] = 10,
			["XI"] = 11,
			["XII"] = 12,
			["XIII"] = 13,
			["XIV"] = 14,
			["XV"] = 15,
		};

	// ---- 正規表現パターン ----

	/// <summary>
	/// ASCII 英数字の連続部分。作品タイトルからタイトル由来の候補を取得するために使用します。
	/// </summary>
	[GeneratedRegex(@"[A-Za-z0-9]+")]
	private static partial Regex RegexAsciiAlphanumeric();

	/// <summary>
	/// 先頭に連続する数字だけを囲んだ括弧表記：[123] / 【123】 / (123) / （123）。
	/// </summary>
	[GeneratedRegex(@"^\s*(?:(?:\[\d+\]|【\d+】|\(\d+\)|（\d+）)\s*)+")]
	private static partial Regex RegexLeadingBracketedNumbers();

	/// <summary>
	/// 「巻ではない」表現（Chapter / Chap / 話 等）。
	/// 大文字小文字を問わず、「Chapter 013」「chapter 013」「Chap 076」「第26話」「26話」等に対応。
	/// </summary>
	[GeneratedRegex(@"(?i)(chapter|chap|raw\s+chapter)\s*\d+|第\d+話|\d+話")]
	private static partial Regex RegexNotVolume();

	/// <summary>
	/// Range パターン：v01-08 / v01-08b / v01-02ss / vol01-06 / vol 01-06 / vol.01-06
	/// Range 末尾の英字サフィックス（s, w, b, ss, 等）は無視します。
	/// </summary>
	[GeneratedRegex(@"(?i)(?:vol[\s._]?|(?<![a-z])v[\s.]?)\s*(?<start>\d+(?:[._]\d+)?)\s*[-]\s*(?<end>\d+(?:[._]\d+)?)(?:\s*[a-z]+)?", RegexOptions.IgnoreCase)]
	private static partial Regex RegexVolumeRange();

	/// <summary>
	/// 日本語パターン：第01巻 / 第1巻 / 第1.5巻 / 01巻 / 1巻 / 1.5巻 / 0巻
	/// </summary>
	[GeneratedRegex(@"(?:第)?(?<num>\d+(?:[._]\d+)?)巻")]
	private static partial Regex RegexJapaneseVolume();

	/// <summary>
	/// vol パターン：vol01 / vol.01 / vol 01 / vol.1 / vol1.5
	/// </summary>
	[GeneratedRegex(@"(?i)vol[\s._]?\s*(?<num>\d+(?:[._]\d+)?)(?![a-z0-9])", RegexOptions.IgnoreCase)]
	private static partial Regex RegexVolPattern();

	/// <summary>
	/// v パターン：v01 / v1 / v1.5 / v01s / v03w（英字サフィックス対応）
	/// 単語の一部を誤検出しないよう、v の直前に非字母字を要求し、
	/// 巻番号直後に英字サフィックスがあってもよい形式。
	/// </summary>
	[GeneratedRegex(@"(?i)(?<![a-z])v\s*(?<num>\d+(?:[._]\d+)?)(?:[a-z]+)?(?![a-z0-9])", RegexOptions.IgnoreCase)]
	private static partial Regex RegexVPattern();

	/// <summary>
	/// 括弧パターン：(1) / (01) / (1.5) / （１） / （１.５）
	/// </summary>
	[GeneratedRegex(@"[（(](?<num>\d+(?:[._]\d+)?)[）)]")]
	private static partial Regex RegexParenPattern();

	/// <summary>
	/// ローマ数字パターン（区切りあり）：I～XV
	/// 直前が文字ではない（文字列先頭または非字母字）、直後が非字母字または文字列末尾。
	/// Title-XIII、Title_XIII、Title (XIII) のような区切りのあるケースに対応。
	/// </summary>
	[GeneratedRegex(@"(?<!\p{L})(?<num>XV|XIV|XIII|XII|XI|X|IX|VIII|VII|VI|V|IV|III|II|I)(?=[^\p{L}]|$)")]
	private static partial Regex RegexRomanNumeral();

	/// <summary>
	/// ローマ数字パターン（タイトル直結）：I～XV
	/// 直前が小文字またはその他の字種（例：MangaTitleXIII、日本語タイトルXIII）。
	/// 直後は文字列末尾のみ。
	/// TITLEXIII のように大文字直後の場合は誤検出しない。
	/// </summary>
	[GeneratedRegex(@"(?<=[\p{Ll}\p{Lo}])(?<num>XV|XIV|XIII|XII|XI|X|IX|VIII|VII|VI|V|IV|III|II|I)$")]
	private static partial Regex RegexAttachedRomanNumeral();

	/// <summary>
	/// 末尾の【～】直前にある巻番号。
	/// タイトル4【電子版特典】 のように、末尾の特典表記の直前に数字が続くケースに対応。
	/// 【】が複数連続するケースは対象外。
	/// </summary>
	[GeneratedRegex(@"(?<num>\d+(?:[._]\d+)?)【[^【】]*】$")]
	private static partial Regex RegexNumberBeforeTrailingBracket();

	/// <summary>
	/// YYYY-MM-DD 形式の日付を除去します。
	/// </summary>
	[GeneratedRegex(@"\d{4}-\d{2}-\d{2}")]
	private static partial Regex RegexDateDashFormat();

	/// <summary>
	/// 8桁数字の日付（YYYYMMDD 形式）を除去します。
	/// </summary>
	[GeneratedRegex(@"\d{8}")]
	private static partial Regex RegexDateEightDigits();

	/// <summary>
	/// タイトル末尾付近の単独数字。
	/// 直前が空白または文字列先頭、直後が文字列末尾・空白・[ のいずれか。
	/// </summary>
	[GeneratedRegex(@"(?<!\S)(?<num>\d+(?:[._]\d+)?)(?=[ \[【]|$)")]
	private static partial Regex RegexTitleTrailingNumber();

	/// <summary>
	/// コロン区切り巖数: タイトル末尾：N
	/// </summary>
	[GeneratedRegex(@":(?<num>\d+(?:[._]\d+)?)$")]
	private static partial Regex RegexColonNumber();

	/// <summary>
	/// 「その N」表記。
	/// </summary>
	[GeneratedRegex(@"その(?<num>\d+(?:[._]\d+)?)")]
	private static partial Regex RegexSonoNumber();

	/// <summary>
	/// 残存する角括弧内の数値のみタグ。
	/// </summary>
	[GeneratedRegex(@"\[(?<num>\d+(?:[._]\d+)?)\]")]
	private static partial Regex RegexBracketNumber();

	/// <summary>
	/// 記号直後の巻数（! ? の直後）。
	/// </summary>
	[GeneratedRegex(@"(?<=[!?])(?<num>\d+(?:[._]\d+)?)(?=[^\p{L}\p{N}]|$)")]
	private static partial Regex RegexTitleSeparatorNumber();

	/// <summary>
	/// 末尾の区切り文字（_ または -）+ 数字。
	/// </summary>
	[GeneratedRegex(@"[_-](?<num>\d+)$")]
	private static partial Regex RegexSeparatorTrailingNumber();

	/// <summary>
	/// タイトル + 空白 + 数字 + ( または [
	/// </summary>
	[GeneratedRegex(@"(?<= )(?<num>\d+(?:[._]\d+)?)(?=[\[\(]|$)")]
	private static partial Regex RegexTitleSpaceNumberBeforeParen();

	/// <summary>
	/// 閉じ括弧・閉じ記号の直後に続く末尾巻番号。
	/// Title)9 / タイトル】9 のような、閉じ記号の直後に空白なしで末尾数字が続くケースに対応。
	/// 数字は文字列末尾にある場合のみ。
	/// </summary>
	[GeneratedRegex(@"[）)】\]]\s*(?<num>\d+(?:[._]\d+)?)$")]
	private static partial Regex RegexClosingBracketTrailingNumber();

	/// <summary>
	/// EPUB の数字～パターン。
	/// タイトル1～サブタイトル～ のような、巻番号直後に「～」でサブタイトルが続くケース。
	/// FormKC 正規化により「～」は標準形に統一される。
	/// </summary>
	[GeneratedRegex(@"(?<num>\d+(?:[._]\d+)?)(?=[～~])")]
	private static partial Regex RegexEpubNumberWithWaveDash();

	/// <summary>
	/// 括弧内の数値。
	/// </summary>
	[GeneratedRegex(@"[（(](?<num>\d+(?:[._]\d+)?)[）)]")]
	private static partial Regex RegexParenNumber();

	/// <summary>
	/// 先頭が数字のみ。
	/// </summary>
	[GeneratedRegex(@"^(?<num>\d+(?:[._]\d+)?)")]
	private static partial Regex RegexLeadingNumber();

	/// <summary>
	/// 末尾の数字 + 英字サフィックスパターン。
	/// 旧 VolumeNumberExtractor で対応していた仕様。
	/// "Gran Familia_02s" / "Title 05w" / "vol08s" 等に対応。
	/// 数字が文字列末尾の英字で終わることを要求（Title_01s_extra のような中央配置は除外）。
	/// </summary>
	[GeneratedRegex(@"(?<num>\d+(?:[._]\d+)?)(?=[A-Za-z]+$)")]
	private static partial Regex RegexTrailingNumberWithSuffix();

	/// <summary>
	/// _v パターン：_v01 / _v1 / _v001
	/// </summary>
	[GeneratedRegex(@"(?i)_v(?<num>\d+(?:[._]\d+)?)", RegexOptions.IgnoreCase)]
	private static partial Regex RegexUnderscoreVPattern();

	/// <summary>
	/// 全n巻パターン：全26巻 → Range 1-26 として解釈
	/// </summary>
	[GeneratedRegex(@"全(?<num>\d+(?:[._]\d+)?)巻")]
	private static partial Regex RegexCompleteVolume();

	/// <summary>
	/// vl 範囲パターン：vl 01-07 / vl01-07 / vl.01-07
	/// </summary>
	[GeneratedRegex(@"(?i)vl[\s._]?\s*(?<start>\d+(?:[._]\d+)?)\s*[-~～]\s*(?<end>\d+(?:[._]\d+)?)", RegexOptions.IgnoreCase)]
	private static partial Regex RegexVlRange();

	/// <summary>
	/// vol 余分なハイフンパターン：vol -01-03 のような「vol スペース -」崩れ
	/// </summary>
	[GeneratedRegex(@"(?i)vol\s*-\s*(?<start>\d+(?:[._]\d+)?)\s*[-]\s*(?<end>\d+(?:[._]\d+)?)", RegexOptions.IgnoreCase)]
	private static partial Regex RegexVolRangeLoose();

	/// <summary>
	/// 丸数字 ①～⑳
	/// </summary>
	[GeneratedRegex(@"(?<vol>[①-⑳])")]
	private static partial Regex RegexCircledNumber();

	/// <summary>
	/// 巻番号の一覧から、重複している巻番号を取得します。
	/// null の巻番号は判定対象から除外します。
	/// </summary>
	/// <param name="volumeNumbers">判定対象の巻番号。</param>
	/// <returns>重複している巻番号（昇順、同一巻番号は1件のみ）。</returns>
	public static IReadOnlyList<decimal> GetDuplicateVolumeNumbers(IEnumerable<decimal?> volumeNumbers)
	{
		return volumeNumbers
			.Where(volumeNumber => volumeNumber.HasValue)
			.Select(volumeNumber => volumeNumber!.Value)
			.GroupBy(volumeNumber => volumeNumber)
			.Where(group => group.Count() > 1)
			.Select(group => group.Key)
			.OrderBy(volumeNumber => volumeNumber)
			.ToList();
	}

	/// <summary>
	/// 巻番号の一覧から、ヌケている整数の巻番号を取得します。
	/// null の巻番号は判定対象から除外し、最小巻番号から最大巻番号までの範囲のみを判定します。
	/// 隣接する巻番号（重複除外・昇順）の差が1より大きい区間について、その区間内の整数を列挙します。
	/// </summary>
	/// <param name="volumeNumbers">判定対象の巻番号。</param>
	/// <returns>ヌケている巻番号（昇順）。</returns>
	public static IReadOnlyList<decimal> GetMissingVolumeNumbers(IEnumerable<decimal?> volumeNumbers)
	{
		var sortedVolumeNumbers = volumeNumbers
			.Where(volumeNumber => volumeNumber.HasValue)
			.Select(volumeNumber => volumeNumber!.Value)
			.Distinct()
			.OrderBy(volumeNumber => volumeNumber)
			.ToList();

		var missingVolumeNumbers = new List<decimal>();

		for (int i = 0; i < sortedVolumeNumbers.Count - 1; i++)
		{
			var lower = sortedVolumeNumbers[i];
			var upper = sortedVolumeNumbers[i + 1];

			if (upper - lower <= 1)
			{
				continue;
			}

			for (var missing = Math.Floor(lower) + 1; missing < upper; missing++)
			{
				missingVolumeNumbers.Add(missing);
			}
		}

		return missingVolumeNumbers;
	}
}
