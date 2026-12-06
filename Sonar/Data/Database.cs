using Sonar.Data.Rows;
using Sonar.Enums;
using System.Collections.Generic;
using Sonar.Data.Details;
using System;
using System.IO;
using System.Reflection;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Linq;
using Sonar.Extensions;

namespace Sonar.Data
{
    /// <summary>
    /// Sonar database without the SQL
    /// </summary>
    public static class Database
    {
        private static readonly SonarLanguage[] s_languages = [..Enum.GetValues<SonarLanguage>().Where(language => language is not SonarLanguage.Default)];
        private static readonly System.Threading.Lock s_patchLock = new();
        private static Action<SonarDb>? s_patcher;
        private static Lazy<SonarDb> s_db = new(LoadEmbeddedDb);
        private static SonarLanguage s_defaultLanguage = SonarLanguage.English;

        internal static SonarDb Instance
        {
            get => s_db.Value;
            set
            {
                lock (s_patchLock)
                {
                    ApplyPatcher(value, s_patcher);
                    s_db = new(value);
                }
            }
        }

        /// <summary>登記一個修補：之後每份資料庫在公開前套用，目前那份也立刻補一次。</summary>
        /// <remarks>
        /// 讀者在別的執行緒無鎖讀已公開的資料庫 ⇒ 修補只能整個換掉列上的物件（例如換上建好的
        /// <see cref="LanguageStrings"/>），不可就地改任何集合。修補必須可重複套用。
        /// </remarks>
        public static void SetPatcher(Action<SonarDb>? patcher)
        {
            lock (s_patchLock) s_patcher = patcher;
            if (patcher is null) return;
            var db = Instance; // 鎖外取：延遲載入本身也會拿這把鎖
            lock (s_patchLock) ApplyPatcher(db, patcher);
        }

        private static void ApplyPatcher(SonarDb db, Action<SonarDb>? patcher)
        {
            if (patcher is null) return;
            try { patcher(db); }
            catch { /* 修補自己記錄失敗；沒補到的資料庫照樣可用 */ }
        }

        internal static void Reset()
        {
            s_db = new(LoadEmbeddedDb);
        }

        private static SonarDb LoadEmbeddedDb()
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream("Sonar.Resources.Db.data") ?? throw new FileNotFoundException($"Couldn't read database resources");

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes, 0, bytes.Length);
            var db = SonarSerializer.DeserializeData<SonarDb>(bytes);
            db.Freeze();
            lock (s_patchLock) ApplyPatcher(db, s_patcher);

            DbLoaded?.SafeInvoke(db);
            return db;
        }

        /// <summary>Invoked whenever a new <see cref="SonarDb"/> instance is loaded to <see cref="Instance"/>.</summary>
        /// <remarks>WARNING: Exceptions swallowed!</remarks>
        public static event Action<SonarDb>? DbLoaded;

        /// <summary>Warning: Slow</summary>
        public static ImmutableArray<byte> ComputeHash() => Instance.ComputeHash();

        /// <summary>Warning: Slow</summary>
        public static bool VerifyHash() => Instance.VerifyHash();

        public static SonarDbInfo GetDbInfo() => Instance.GetDbInfo();

        #region Language
        public static SonarLanguage DefaultLanguage
        {
            get => s_defaultLanguage;
            set => s_defaultLanguage = ResolveLanguage(value);
        }

        public static IEnumerable<SonarLanguage> Languages => s_languages;

        /// <summary>Resolve which language to return (in case not all languages are supported)</summary>
        /// <returns>Resolved language</returns>
        public static SonarLanguage ResolveLanguage(SonarLanguage language, IEnumerable<SonarLanguage> languages, bool throwOnInvalid = true)
        {
            if (!languages.Any())
            {
                AG.ThrowHelper.ThrowIf(throwOnInvalid, static () => new ArgumentException("No valid languages"));
                languages = s_languages;
            }

            if (!languages.All(static language => s_languages.Contains(language)))
            {
                AG.ThrowHelper.ThrowIf(throwOnInvalid, static (languages) => new ArgumentException($"Invalid languages detected: {string.Join(", ", languages.Where(language => !s_languages.Contains(language)))}"), languages);
                languages = languages.Where(s_languages.Contains); // Remove all invalid languages
                return ResolveLanguage(language, languages, throwOnInvalid); // ASSERT: Only a single recursion will happen
            }

            if (!Enum.IsDefined(language))
            {
                AG.ThrowHelper.ThrowIf(throwOnInvalid, static () => new ArgumentException("Invalid Language: {language}"));
                language = DefaultLanguage;
            }

            if (language is SonarLanguage.Default) language = SonarLanguage.English;
            if (!languages.Contains(language))
            {
                // 缺繁中時先退簡中、再退英文；資料裡的第一個語言多半是日文，排最後。
                if (language is SonarLanguage.ChineseTraditional)
                {
                    if (languages.Contains(SonarLanguage.ChineseSimplified)) return SonarLanguage.ChineseSimplified;
                    if (languages.Contains(SonarLanguage.English)) return SonarLanguage.English;
                }
                return languages.First();
            }
            return language;
        }

        public static SonarLanguage ResolveLanguage(SonarLanguage language, bool throwOnInvalid = true) => ResolveLanguage(language, s_languages, throwOnInvalid);
        #endregion

        public static double Timestamp => Instance.Timestamp;
        public static ReadOnlySpan<byte> Hash => Instance.Hash.AsSpan();
        public static string HashString => Instance.HashString;
        public static SonarDbIndexesFacade Indexes => Instance.Indexes;

        #region Dictionaries and Lists
        public static IReadOnlyDictionary<uint, WorldRow> Worlds => Instance.Worlds.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, DatacenterRow> Datacenters => Instance.Datacenters.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, RegionRow> Regions => Instance.Regions.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, AudienceRow> Audiences => Instance.Audiences.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, HuntRow> Hunts => Instance.Hunts.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, FateRow> Fates => Instance.Fates.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, MapRow> Maps => Instance.Maps.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, ZoneRow> Zones => Instance.Zones.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, WeatherRow> Weathers => Instance.Weathers.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, AetheryteRow> Aetherytes => Instance.Aetherytes.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, WorldTravelRow> WorldTravelData => Instance.WorldTravelData.ToIReadOnlyDictionaryUnsafe();
        public static IReadOnlyDictionary<uint, EventRow> Events => Instance.Events.ToIReadOnlyDictionaryUnsafe();
        #endregion

        #region Utility Helpers
        public static WorldTravelHelper WorldTravel => Instance.WorldTravel;
        #endregion

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static IReadOnlyDictionary<TKey, TValue> ToIReadOnlyDictionaryUnsafe<TKey, TValue>(this IDictionary<TKey, TValue> dict) => Unsafe.As<IReadOnlyDictionary<TKey, TValue>>(dict);
    }
}
