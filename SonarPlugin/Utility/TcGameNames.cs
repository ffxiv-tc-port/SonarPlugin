using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;
using Microsoft.Extensions.Logging;
using Sonar.Data;
using Sonar.Data.Details;
using Sonar.Enums;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SonarPlugin.Utility
{
    /// <summary>
    /// 台服用戶端：從遊戲資料補 Sonar 資料庫的繁中名稱（F.A.T.E. 名、地圖名、地區名）。
    /// </summary>
    /// <remarks>
    /// 本檔假設與契約：
    /// - 名稱在建構時一次讀完，<see cref="Apply"/> 只查自己的字典、不碰 Lumina，可在任何執行緒跑。
    /// - F.A.T.E. 與地圖名以遊戲表為準（內建資料的繁中有與遊戲不同的）；地區名只補缺的。
    /// - 只換掉整個 <see cref="LanguageStrings"/> 物件，不改既有物件，配合 <see cref="Database.SetPatcher"/> 的契約。
    /// </remarks>
    internal sealed partial class TcGameNames
    {
        private const int MaxMacroDepth = 4;

        private readonly FrozenDictionary<uint, string> _fateNames;
        private readonly FrozenDictionary<uint, string> _zoneNames;
        private readonly FrozenDictionary<uint, string> _regionNames;
        private readonly ILogger _logger;
        private int _reported; // Interlocked：每次插件載入只寫一行統計

        private TcGameNames(FrozenDictionary<uint, string> fates, FrozenDictionary<uint, string> zones, FrozenDictionary<uint, string> regions, ILogger logger)
        {
            this._fateNames = fates;
            this._zoneNames = zones;
            this._regionNames = regions;
            this._logger = logger;
        }

        /// <summary>台服用戶端才登記修補；其他語言的遊戲表不是繁中，寫進繁中欄位反而錯。</summary>
        public static void Install(IDataManager data, ILogger logger)
        {
            try
            {
                if (!IsTraditionalChineseClient(data.Language)) return;
                var names = Read(data, logger);
                Database.SetPatcher(names.Apply);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Unable to read Traditional Chinese names from game data; Sonar keeps its built-in names");
            }
        }

        private static bool IsTraditionalChineseClient(ClientLanguage language)
        {
            var num = (int)language;
            var name = Enum.GetName(language);
            return num == 7 || name is "ChineseTraditional" or "TraditionalChinese";
        }

        private static TcGameNames Read(IDataManager data, ILogger logger)
        {
            var fates = new Dictionary<uint, string>();
            foreach (var fate in data.GetExcelSheet<Fate>())
            {
                var name = ExtractText(fate.Name, data, 0);
                if (IsUsable(name)) fates[fate.RowId] = name;
            }

            var placeNames = data.GetExcelSheet<PlaceName>();
            string? PlaceNameText(uint rowId)
            {
                if (rowId == 0) return null;
                var row = placeNames.GetRowOrDefault(rowId);
                if (row is null) return null;
                var text = row.Value.Name.ExtractText();
                return IsUsable(text) ? text : null;
            }

            var zones = new Dictionary<uint, string>();
            var regions = new Dictionary<uint, string>();
            foreach (var territory in data.GetExcelSheet<TerritoryType>())
            {
                if (PlaceNameText(territory.PlaceName.RowId) is { } zoneName) zones[territory.RowId] = zoneName;
                if (PlaceNameText(territory.PlaceNameRegion.RowId) is { } regionName) regions[territory.RowId] = regionName;
            }

            return new(fates.ToFrozenDictionary(), zones.ToFrozenDictionary(), regions.ToFrozenDictionary(), logger);
        }

        // 遊戲表用全形問號當「尚未公開」的佔位名。
        private static bool IsUsable(string? text) => !string.IsNullOrWhiteSpace(text) && text.AsSpan().Trim().IndexOfAnyExcept("？?") >= 0;

        private void Apply(SonarDb db)
        {
            try
            {
                var fates = 0;
                foreach (var fate in db.Fates.Values)
                {
                    if (this._fateNames.TryGetValue(fate.Id, out var name) && WithTraditional(fate.Name, name, true) is { } replaced)
                    {
                        fate.Name = replaced;
                        fates++;
                    }
                }

                var zones = 0;
                foreach (var zone in db.Zones.Values)
                {
                    if (this._zoneNames.TryGetValue(zone.Id, out var name) && WithTraditional(zone.Name, name, true) is { } replaced)
                    {
                        zone.Name = replaced;
                        zones++;
                    }
                    if (this._regionNames.TryGetValue(zone.Id, out var region) && WithTraditional(zone.Region, region, false) is { } replacedRegion)
                    {
                        zone.Region = replacedRegion;
                    }
                }

                if (Interlocked.Exchange(ref this._reported, 1) == 0)
                {
                    this._logger.LogInformation("Traditional Chinese names from game data applied: {Fates} F.A.T.E. names, {Zones} zone names", fates, zones);
                }
            }
            catch (Exception ex)
            {
                this._logger.LogWarning(ex, "Applying Traditional Chinese names from game data failed; some names may show in another language");
            }
        }

        /// <returns>要換上的新物件；不需要換時回 <see langword="null"/>。</returns>
        private static LanguageStrings? WithTraditional(LanguageStrings current, string name, bool overwrite)
        {
            if (current.TryGetValue(SonarLanguage.ChineseTraditional, out var existing) && (!overwrite || existing == name)) return null;

            var result = new LanguageStrings();
            foreach (var (language, text) in current) result[language] = text;
            result[SonarLanguage.ChineseTraditional] = name;
            return result;
        }

        /// <summary>取純文字；<c>sheet</c> 巨集（F.A.T.E. 名裡引用怪物或道具名）展開成該列的名字，比照上游資料產生器。</summary>
        private static string ExtractText(ReadOnlySeString text, IDataManager data, int depth)
        {
            var builder = new StringBuilder();
            foreach (var payload in text.AsSpan())
            {
                switch (payload.Type)
                {
                    case ReadOnlySePayloadType.Text:
                        builder.Append(Encoding.UTF8.GetString(payload.Body));
                        break;
                    case ReadOnlySePayloadType.Macro:
                        switch (payload.MacroCode)
                        {
                            case MacroCode.NewLine: builder.Append(Environment.NewLine); break;
                            case MacroCode.NonBreakingSpace: builder.Append(' '); break;
                            case MacroCode.Hyphen: builder.Append('-'); break;
                            case MacroCode.SoftHyphen: builder.Append('­'); break;
                            case MacroCode.Sheet:
                                if (depth < MaxMacroDepth) builder.Append(ExpandSheetMacro(payload.ToString(), data, depth + 1));
                                break;
                        }
                        break;
                }
            }
            return builder.ToString();
        }

        private static string? ExpandSheetMacro(string macro, IDataManager data, int depth)
        {
            var match = SheetMacroRegex().Match(macro);
            if (!match.Success || !uint.TryParse(match.Groups["rowId"].ValueSpan, out var rowId)) return null;
            return match.Groups["sheetName"].Value switch
            {
                "BNpcName" => data.GetExcelSheet<BNpcName>().GetRowOrDefault(rowId) is { } npc ? ExtractText(npc.Singular, data, depth) : null,
                "EventItem" => data.GetExcelSheet<EventItem>().GetRowOrDefault(rowId) is { } item ? ExtractText(item.Name, data, depth) : null,
                _ => null,
            };
        }

        [GeneratedRegex(@"^<sheet\((?<sheetName>.+?),(?<rowId>\d+?),(?<num2>\d+?)\)>$", RegexOptions.CultureInvariant)]
        private static partial Regex SheetMacroRegex();
    }
}
