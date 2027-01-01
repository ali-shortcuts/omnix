using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>One structural learning hint for the build path.</summary>
    public sealed class RecipeAdvice
    {
        public string Text = "";          // bounded, structure-only, model facing (en)
        public string TextFa = "";        // same advice for the fa preview (user facing)
        public string RecipeHash = "";
        public string SuggestedTemplate;  // proven template for this domain, or null
        public bool ExactShape;           // recipe hash == spec structural hash
        public bool Proven;               // evidence-backed, see RecipeAdvisor.IsProven
        public bool RepeatedFailure;      // exact shape failed >=2, never succeeded
        public double Score;              // 0..1 structural similarity
        public double Confidence;         // 0..1 evidence strength, see ConfidenceOf
    }

    /// <summary>
    /// Consumption side of learning (docs/LEARNING.md): recipes were
    /// write-only — recorded after every build and fetched in the pack, but
    /// nothing in the build path ever read them. This advisor closes the
    /// loop safely:
    ///  - inputs are re-sanitized clones, so only ASCII entity/field keys,
    ///    field types, template/kind names and counts can ever surface
    ///    (never titles, labels, rows or values — recipes cannot hold them);
    ///  - advice is advisory text for the preview / spec-repair reply; it
    ///    never mutates a spec, never blocks a build, never uploads;
    ///  - pack template defaults only fill parameters the model/user did
    ///    not supply, and only after whitelist validation (capacity range,
    ///    language fa/en), so a fetched pack cannot smuggle behaviour.
    /// Pure logic: callers supply local recipes + the current pack.
    /// </summary>
    public static class RecipeAdvisor
    {
        public const int MaxAdviceChars = 600;

        /// <summary>
        /// Local + pack recipes merged by hash. Counts take the max, not the
        /// sum: a pack recipe may BE this user's shared recipe (or the seed
        /// of the same template they just built), so summing double-counts
        /// one body of evidence and inflates confidence on every fetch.
        /// </summary>
        public static List<BuildRecipe> MergeSources(
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            var byHash = new Dictionary<string, BuildRecipe>(StringComparer.Ordinal);
            // Bounded walk: local store (500) + pack (2000) are the only
            // legitimate sources; a hostile enumerable cannot make the
            // build path clone unboundedly.
            foreach (var source in new[]
                     {
                         (local ?? Enumerable.Empty<BuildRecipe>())
                             .Take(RecipeStore.MaxRecipes),
                         pack != null && pack.Recipes != null
                             ? pack.Recipes.Take(KnowledgePack.MaxRecipes)
                             : Enumerable.Empty<BuildRecipe>()
                     })
                foreach (var recipe in source)
                {
                    if (recipe == null) continue;
                    var clean = recipe.Clone(); // re-sanitize + recompute hash
                    BuildRecipe existing;
                    if (!byHash.TryGetValue(clean.Hash, out existing))
                    {
                        byHash[clean.Hash] = clean;
                        continue;
                    }
                    // One cumulative rule everywhere (counts max, outcome
                    // from the most recent copy): Corrections=min here
                    // let a pack seed's 0 erase local repair history.
                    RecipeMemory.MergeCumulative(existing, clean);
                }
            return byHash.Values.ToList();
        }

        /// <summary>
        /// Evidence strength 0..1, combining three signals proven memory
        /// systems keep separate (ChatGPT/Claude recency, Devin/Cursor
        /// human-approved knowledge, temporal-validity stores):
        ///  - Wilson lower bound (z=1.96) of success/(success+failure), so
        ///    1/0 (~0.21) is weaker than 20/1 (~0.76) and 51/50 (~0.41)
        ///    is not "proven" the way 3/0 (~0.44) is;
        ///  - recency decay with a 365-day half-life floored at 0.5, so old
        ///    evidence fades but a tested Afghan template never expires;
        ///  - a corrections penalty, so a shape that needed many model
        ///    repair rounds ranks below one that verified first try.
        /// </summary>
        public static double ConfidenceOf(BuildRecipe recipe, DateTime utcNow)
        {
            if (recipe == null) return 0;
            // Clamp like the parser does: hand-mutated public fields at
            // Int32 extremes overflowed success+failure into nonsense.
            int success = ClampCount(recipe.SuccessCount);
            int failure = ClampCount(recipe.FailureCount);
            int total = success + failure;
            if (total == 0) return 0;
            double p = (double)success / total;
            const double z = 1.96;
            double denom = 1 + z * z / total;
            double centre = p + z * z / (2 * total);
            double margin = z * Math.Sqrt(
                (p * (1 - p) + z * z / (4 * total)) / total);
            double wilson = Math.Max(0, (centre - margin) / denom);

            double recency = 0.85; // unknown age: slightly discounted
            DateTime lastSeen;
            if (DateTime.TryParseExact(recipe.LastSeenUtc ?? "",
                    "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out lastSeen))
            {
                double ageDays = (utcNow - lastSeen).TotalDays;
                // A future-dated recipe (hostile pack / wrong clock) must
                // not keep full recency until its date arrives.
                recency = ageDays < -1
                    ? 0.5
                    : 0.5 + 0.5 * Math.Pow(0.5, Math.Max(0, ageDays) / 365.0);
            }
            double corrections = 1.0 /
                (1.0 + 0.1 * Math.Min(5, Math.Max(0, recipe.Corrections)));
            return Math.Min(1, wilson * recency * corrections);
        }

        public static double ConfidenceOf(BuildRecipe recipe)
        {
            return ConfidenceOf(recipe, DateTime.UtcNow);
        }

        private static int ClampCount(int count)
        {
            return Math.Max(0, Math.Min(1000000, count));
        }

        /// <summary>Proven = successes outweigh failures AND evidence is real.</summary>
        public static bool IsProven(BuildRecipe recipe)
        {
            return recipe != null &&
                   ClampCount(recipe.SuccessCount) >
                       ClampCount(recipe.FailureCount) &&
                   ConfidenceOf(recipe) >= 0.10;
        }

        /// <summary>
        /// Best structural advice for a spec about to be built, or null when
        /// memory has nothing relevant. Exact-shape history wins; otherwise
        /// the most similar proven shape (entity + field key/type overlap).
        /// </summary>
        public static RecipeAdvice AdviseForSpec(DatabaseSpec spec, string templateName,
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            if (spec == null) return null;
            var recipes = MergeSources(local, pack);
            if (recipes.Count == 0) return null;
            string hash;
            try { hash = RecipeMemory.StructuralHash(spec); }
            catch { return null; }
            var shape = RecipeMemory.FromSpec(spec, templateName, false, 0);

            var exact = recipes.FirstOrDefault(r => r.Hash == hash);
            if (exact != null) return Describe(exact, 1.0, true);

            BuildRecipe best = null;
            double bestRanked = 0;
            double bestScore = 0;
            // Shape tokens once: Similarity rebuilt both token sets per
            // recipe (up to 2500 merged), including the invariant shape.
            var shapeTokens = Tokens(shape);
            foreach (var recipe in recipes
                         .OrderBy(r => r.Hash, StringComparer.Ordinal))
            {
                if (!IsProven(recipe)) continue;
                double score = Similarity(shapeTokens, Tokens(recipe));
                if (score < 0.45) continue;
                // Rank by similarity weighted by evidence strength; a
                // language mismatch (fa shape proven, en spec) and a
                // different domain kind both discount, never exclude.
                double ranked = score * (0.5 + 0.5 * ConfidenceOf(recipe));
                if (recipe.Language != shape.Language) ranked *= 0.9;
                if (shape.Kind != "custom" && recipe.Kind != "custom" &&
                    recipe.Kind != shape.Kind) ranked *= 0.95;
                // Deterministic: hash order + strict > keeps ties stable
                // across processes instead of dictionary-order luck.
                if (ranked > bestRanked)
                {
                    bestRanked = ranked;
                    bestScore = score;
                    best = recipe;
                }
            }
            return best == null ? null : Describe(best, bestScore, false);
        }

        /// <summary>
        /// Advice when the model's spec failed: if the user's words name a
        /// domain whose template shape is proven in memory, name that
        /// template for the retry. Null when nothing proven matches.
        /// </summary>
        public static RecipeAdvice AdviseForRequest(string requestText,
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            var detected = AfghanIntent.Detect(requestText);
            string expected = detected.Template ?? detected.FallbackTemplate;
            if (expected == null) return null;
            var recipes = MergeSources(local, pack)
                .Where(r => (r.Template == expected || r.Kind == expected) &&
                            IsProven(r))
                .OrderByDescending(r => ConfidenceOf(r))
                .ThenByDescending(r => r.SuccessCount - r.FailureCount)
                .ThenByDescending(r => r.LastSeenUtc, StringComparer.Ordinal)
                .ThenBy(r => r.Hash, StringComparer.Ordinal)
                .ToList();
            if (recipes.Count == 0) return null;
            var advice = Describe(recipes[0], 1.0, false);
            advice.SuggestedTemplate = expected;
            advice.Text = Bound(
                "LEARNING: prefer {\"template\":\"" + expected + "\"} over a " +
                "hand-written spec — that shape verified " +
                recipes[0].SuccessCount + " time(s) in OMNIX memory (" +
                ShapeSummary(recipes[0]) + ").");
            advice.TextFa = Bound(
                "یادگیری: قالب «" + expected + "» در حافظهٔ OMNIX " +
                recipes[0].SuccessCount + " بار بررسی و تأیید شده است.");
            return advice;
        }

        /// <summary>
        /// Fills missing-or-invalid build parameters from pack template
        /// defaults (template-specific key wins over default.*). Only
        /// capacity (20..500) and language (fa/en) are consumable; anything
        /// else in the pack is ignored. Returns the keys applied. A valid
        /// supplied value is never overridden; a weak model's garbage
        /// ("capacity":"many", "language":"ps") no longer blocks the
        /// learned default the way a merely-present key used to.
        /// </summary>
        public static List<string> ApplyTemplateDefaults(
            JObject args, string templateName, KnowledgePack pack)
        {
            var applied = new List<string>();
            if (args == null || pack == null || pack.TemplateDefaults == null)
                return applied;
            string template = RecipeMemory.SanitizeKind(templateName, allowEmpty: true);

            if (!ValidCapacity(args["capacity"]))
            {
                string raw = Default(pack, template, "capacity");
                int capacity;
                if (raw != null && int.TryParse(raw.Trim(), NumberStyles.None,
                        CultureInfo.InvariantCulture, out capacity) &&
                    capacity >= 20 && capacity <= 500)
                {
                    args["capacity"] = capacity;
                    applied.Add("capacity");
                }
            }
            if (!ValidLanguage(args["language"]))
            {
                string raw = Default(pack, template, "language");
                string language = (raw ?? "").Trim().ToLowerInvariant();
                if (language == "fa" || language == "en")
                {
                    args["language"] = language;
                    applied.Add("language");
                }
            }
            return applied;
        }

        private static bool ValidCapacity(JToken token)
        {
            if (token == null) return false;
            long value;
            if (token.Type == JTokenType.Integer)
            {
                try { value = (long)token; } catch { return false; }
            }
            else if (token.Type == JTokenType.String)
            {
                int parsed;
                if (!int.TryParse(((string)token ?? "").Trim(),
                        NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
                    return false;
                value = parsed;
            }
            else return false;
            return value >= 20 && value <= 500;
        }

        private static bool ValidLanguage(JToken token)
        {
            if (token == null || token.Type != JTokenType.String) return false;
            string language = ((string)token ?? "").Trim().ToLowerInvariant();
            return language == "fa" || language == "en";
        }

        /// <summary>
        /// Proactive memory for the system prompt (the proven-product
        /// pattern: Claude/ChatGPT/Copilot inject relevant memory BEFORE
        /// the model acts, not only after a failure). Bounded, structure
        /// only: top proven templates by confidence. Null when memory has
        /// no proven template, so a fresh install's prompt is unchanged
        /// apart from the bundled seeds.
        /// </summary>
        public static string PromptHint(
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            var proven = MergeSources(local, pack)
                .Where(r => r.Template.Length > 0 && IsProven(r))
                .GroupBy(r => r.Template, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(r => ConfidenceOf(r))
                              .ThenBy(r => r.Hash, StringComparer.Ordinal).First())
                .OrderByDescending(r => ConfidenceOf(r))
                .ThenBy(r => r.Template, StringComparer.Ordinal)
                .Take(5)
                .ToList();
            if (proven.Count == 0) return null;
            return Bound(
                "LEARNING (OMNIX memory, structure only): proven database " +
                "templates, strongest first: " +
                string.Join(", ", proven.Select(r =>
                    r.Template + " (verified " + r.SuccessCount +
                    ", failed " + r.FailureCount + ")").ToArray()) +
                ". When the user's domain matches one, prefer " +
                "{\"template\":\"<name>\"} over a hand-written spec; user " +
                "instructions and the intent cross-check still win.");
        }

        public const int MaxCatalogueHintChars = 1200;
        public const int CatalogueTopK = 3;

        // Dari domain label -> catalogue kind, for known domains
        // AfghanIntent detects without a template (نانوایی has no
        // template, but the 1,464-type catalogue has a bakery
        // structure). Template/fallback kinds need no entry here.
        private static readonly Dictionary<string, string>
            CatalogueKindByDomain =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "نانوایی", "bakery" },
                { "ورکشاپ", "workshop" },
                { "ترانسپورت", "transport" },
                { "سلمانی", "salon" },
                { "خیاطی", "tailoring" },
                { "کتابخانه", "library" },
                { "لابراتوار", "lab" },
                { "چاپخانه", "printing" },
                { "سالون عروسی", "event_wedding" },
                { "رهنمای معاملات", "rent_real_estate" },
                { "زراعت", "farming" },
                { "دفتر نقدی", "cashbook" },
                { "دارایی ثابت", "assets_procurement" },
                { "تدارکات", "assets_procurement" },
                { "تخصیص بودجه", "budget" },
                { "لباس فروشی", "clothing" },
                { "مواد تعمیراتی", "construction_costing" },
                { "کرایه موتر", "transport" },
                { "عریضه", "government_registers" },
                { "رخصتی‌ها", "attendance_payroll" },
                { "دوسیه و آرشیف", "correspondence" },
                { "کورس آموزشی", "university_exams" },
                // Butcher / money-exchange have no catalogue
                // kind of their own; without a mapping their
                // detection (قصابی beats دکان, hawala beats
                // shop) retrieved no hint at all. A meat shop
                // is a shop structure, a sarafi ledger is a
                // cash book.
                { "قصابی", "shop" },
                { "صرافی", "cashbook" },
            };

        // Templates with no catalogue kind of their own map to
        // the closest catalogue structure instead of scoring
        // nothing (معاش دولتی retrieved no hint at all before).
        private static readonly Dictionary<string, string>
            CatalogueKindByTemplate =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "gov_payroll", "attendance_payroll" },
                { "school", "university_exams" },
            };

        // Matched alias -> catalogue kind when the alias names a
        // catalogue kind more precisely than its build template:
        // هوتل builds on the restaurant template but retrieves
        // the hotel structure, شفاخانه is a hospital (کلینیک is
        // the clinic), مالداری is livestock, not crop farming.
        // The alias kind replaces the template/domain bonus, so
        // the less precise kind cannot ride along in top-k.
        private static readonly Dictionary<string, string>
            CatalogueKindByAlias =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "هوتل", "hotel" }, { "hotel", "hotel" },
                { "hotl", "hotel" },
                { "شفاخانه", "hospital" },
                { "hospital", "hospital" },
                { "مالداری", "livestock" },
                { "livestock", "livestock" },
                // Pashto hospital, like شفاخانه.
                { "روغتون", "hospital" },
            };

        // Bare generic shop words: a specific domain term in the
        // same request (jewellery store, clothing store, عمده
        // فروشی, online store) must outrank the generic shop
        // detection, so these score below a domain-phrase hit
        // (45) even after their shop token bonus, instead of
        // full template strength. A lone generic shop still
        // clears the threshold and ranks first.
        private static readonly HashSet<string>
            GenericShopAliases =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "دکان", "دوکان", "فروشگاه", "مغازه", "هټۍ", "فروشی", "پلورنځی", "خرڅلاو",
                "shop", "store", "dokan", "dukaan"
            };

        // Bare domain nouns that are often a field, an asset or
        // an input of another database rather than the business
        // itself: خوراکه is animal feed in مرغداری خوراکه مرغ,
        // طلا is a zakatable asset in زکات طلا, موبایل a phone
        // field, بست a vacant post in بست های خالی استخدام.
        // The specific forms (خوراکه فروشی, طلا فروشی, موبایل
        // فروشی, بست و قدم) are longer aliases and keep full
        // strength; the bare noun scores like a generic shop
        // so a domain phrase in the same request outranks it,
        // while alone it still retrieves its own kind.
        private static readonly HashSet<string>
            WeakBareAliases =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "خوراکه", "طلا", "gold", "موبایل", "مبایل",
                "mobile", "دوا", "بست", "قدم"
            };

        // Domain terms (Dari + English) for catalogue kinds
        // AfghanIntent does not name, or names only through a
        // generic word. A whole-word phrase hit is strong
        // evidence, like an intent detection but weaker, so it
        // never outranks a detected template and is filtered
        // out of top-k beside one. Whole-word only: بانک inside
        // بانکی (bank account of a shop) is not bank
        // reconciliation, and کرایه in کرایه موتر is transport.
        // Cycle-9 audit appended to the kind entries below:
        // new Afghan domains (کبابی, بستنی/نسوار/روزنامه فروشی,
        // گیم نت, کافی نت, لوازم خانگی, سیمان/خشت فروشی, کلید
        // سازی, باغبانی, اسب داری, کشمش/شیر/ماست فروشی, زایشگاه,
        // آزمایشگاه, انستیتوت, مهد کودک, یتیم خانه, قرض الحسنه,
        // بورس, اجاره خانه, مهمانسرا, غذاخوری, بانکداری),
        // English misspellings (resturant, pharmasy, warehose,
        // inventry, attendence, hospitel, bakary, grosery,
        // jewelery), transliterations (qasabi, salmani,
        // khayati, kitabkhana, zaraat, maldaari, mehmankhana,
        // shafakhana, rogtun, darmaltun, pohantun, bima, qarz,
        // gudam, daftar naqdi, ariza, tazkira, shahrwali) and
        // Pashto spellings (ګدام, مېلمستون, حاضرۍ, ناروغان,
        // ډاکټر, سابه/مالګه/بوره/وریژې, پلورنځی forms). English
        // template-alias phrases (gold shop, fuel station,
        // mobile shop, book shop, barber shop...) make the
        // glued token form (goldshop) match too.
        // Cycle-10 audit appended: occupation nouns (قصاب,
        // خیاط, سلمان, چوپان, نلدوان, رنگمال, کلید ساز...),
        // Pashto هټۍ compounds, veterinary specialization
        // (کلینیک حیوانی, animal clinic), دامداری/پرورش ماهی,
        // استخر/فوتسال, دفتر اسناد رسمی, لوژستیک, اعانه,
        // دارالحفاظ, دخل و خرج, مصارف خانه, ولسوالی,
        // English shop compounds (cement/hardware/appliance/
        // generator/medical/provision/department store) and
        // transliterations (baghdari, chaykhana, ziraat,
        // gosht foroshi, musafir khana, dawai foroshi).
        // Misspellings are NOT listed one by one any more:
        // PhraseBonusByKind fuzzy-matches single-word phrases
        // at Damerau distance 1 (restraunt, pharamcy,
        // رستورنت, سلمانۍ), below exact-phrase strength.
        // Cycle-11 audit appended: کانکور/دارالعلوم/دانشگاه
        // خصوصی, ثبت احوال/مدیریت ترافیک/راجستر مراجعین,
        // برشنا/بل برق/بل آب utility billing, اداره پست,
        // سره میاشت/هلال احمر/خانه سالمندان, مال بازار,
        // کشتارگاه/مسلخ, کشمش خانه/سیلو, بوقلمون/کبوتر داری,
        // Pashto کرنه/نایی/درزی/ګنډل, پیرایشگاه, لوازم یدکی/
        // برق موتر, کارواش/صافکاری/تعمیرگاه موتر, بنگاه
        // معاملات, پیمانکاری/آهن آلات, لوازم آشپزخانه (its
        // glued form contains خانه فروشی, the rent phrase),
        // مانتو/روسری فروشی, جواهر سازی/سنگ قیمتی, آژانس
        // هواپیمایی/کرایه لاری, شرکت امنیتی, حسابرسی,
        // صحافی/انتشارات/دارالنشر, لباس عروس/مزون, تکواندو/
        // کریکت/بزکشی, تجهیزات طبی, عملیات خانه, English
        // X-shop/store specifics (vegetable/fruit/kebab/
        // battery/seed/silver/bridal/laptop/solar/cement/
        // glass shop, pet/convenience store, mini mart),
        // service compounds (car wash, dry cleaning, fast
        // food, wedding/event planner, catering, tour/bus/
        // truck, property/apartment rental, electrical/
        // painting/cleaning/security, training/language/
        // computer/exam center, cattle/bee farm, grain/
        // cold store, trading/currency/money changer,
        // audit/law/notary, passport/traffic/post office,
        // electricity/water bill, football/cricket/martial
        // arts/yoga, beauty parlour, instagram/facebook
        // shop, delivery/courier, hostel, fleet management,
        // fish market, x ray) and X-foroshi transliterations
        // (miveh/sabzi/nan/chai/ketab/rang/gul/kafsh/saat/
        // asal/murgh/mahi/shir/ahan/siman foroshi); farmacy
        // is listed because fuzzy needs the same first letter.
        // Cycle-12 audit appended: قباله/ثبت شرکت/جواز
        // تجارت, شرکت هوایی/موتر لاین/بس شهری/تکت طیاره,
        // ادویه جات, کارخانه/سنگبری/آجر پزی/سفالگری/
        // نوشابه سازی, حلبی/رادیاتور سازی/صندلی دوزی,
        // سمعک, والیبال/بسکتبال, سرک/پل سازی, فایبر نوری,
        // سالون کنفرانس/فیلمبرداری/گل آرایی, رینگ/شیشه
        // موتر/باطری سازی, پرده شویی/اتو کشی/خشکشویی,
        // منتو/آش فروشی/کباب خانه, کلچه پزی/کیک فروشی,
        // تیل خاک, کود حیوانی/تخم سبزیجات/نهال میوه,
        // بلدرچین/مرغابی, پرواربندی/بره فروشی, Pashto
        // ځمکې کرایه, برېښنا/اوبو بل, پیسو تبادله, جومات
        // مرسته, ډیزل, سړه خونه, چرګانو/پسونو, شاتو مچۍ,
        // کمپیوټر, یخچال پلورنځی, ودونو تالار, خواږه
        // پلورنځی, ټکس, English X-shop specifics
        // (hardware/tile/marble/timber/brick/cake/burger/
        // diamond/camera/paint shop, fabric store,
        // furniture/carpet showroom), repair services
        // (generator/fridge/washing machine/laptop/mobile
        // repairing, shoe repairing, locksmith, pest
        // control), mills and works (textile/rice mill,
        // slaughterhouse, tannery, garment factory),
        // clubs (karate, boxing/swimming/tennis club),
        // cinema, wedding dress, banquet hall, tent
        // rental, makeup artist, hair/nail salon, spa
        // massage, diagnostic centre, pathology lab,
        // stock brokerage, property dealer, road/bridge
        // construction, web design, publishing house,
        // air conditioner, refrigerator, kitchen/home
        // appliances, ironing service, carpet cleaning,
        // rent a car, freight forwarding, airline, water
        // tanker, motel, gas/lpg cylinder, spare parts,
        // car accessories, engine oil, animal shelter,
        // pet grooming, mushroom farm, juice bar, coffee
        // house.
        // Cycle-13 audit appended: Dari productive
        // compounds (X سازی/بافی/دوزی/پزی/کاری/کشی/داری,
        // کشت X, فارم شتر/اسب, مرکز واکسین/تداوی/توانبخشی/
        // تشخیصیه, دفتر مهندسی, کرایه ماشین آلات, دیکوریشن/
        // نورپردازی/صدابرداری عروسی, ترمیم بخاری/ماشین
        // خیاطی, نصب آنتن, سیم پیچی/گیربکس/انجین/اگزاست/
        // جلو بندی موتر, دینام/آپارات/بالانس, آیینه/قاب/
        // الماری/کرکره سازی, کورس ریاضی, تدریس/حفظ قرآن,
        // نمایشگاه کتاب/موتر, دادگاه, پولیس, احصائیه,
        // اتاق تجارت, منابع بشری/ارزیابی عملکرد, مرکز
        // تماس, توزیع مویرگی/پخش عمده, انبارداری, اسباب
        // کشی, مصارف/بودجه عروسی, پیگیری وزن/کاهش وزن,
        // فوتبال), Pashto oblique domains (د خوراکي توکو/
        // سبزیجاتو/چای/شیدو/مستو/پنیر دوکان, د ټایرونو/
        // بېټرۍ/ګازو/سمنټو/اوسپنې/تلویزیون/سپینو زرو دوکان,
        // د اسونو/اوښانو فارم, د بوټانو جوړول, د خښتو داش,
        // د کورونو خرڅلاو, د موټرو کرایه, د بسونو/بار وړلو
        // شرکت, د حج او عمرې/ویزې دفتر, د چاپ مطبعه, د
        // ودونو سالون, د کباب دوکان, مینځل, د برېښنا ترمیم,
        // رنګول, د بام ترمیم, څاه کیندل, سرک/پل/ودانۍ
        // جوړول, ورېښم, سپما), English academy/club/hall/
        // rental/company/agency domains (music/football/
        // swimming academy, chess/snooker/bowling club,
        // theatre/concert/exhibition/conference/meeting
        // room, coworking/office/shop rental, bus terminal,
        // railway/shipping/moving, news agency, magazine
        // publishing, advertising agency, fashion design,
        // bridal makeup, henna/mehndi artist, videography,
        // dj/sound system/chair table rental, donut shop,
        // ice cream parlour, smoothie/shisha/hookah,
        // gaming cafe, zoo/aquarium/pet boarding, horse
        // riding/camel farm, silkworm/hydroponic/vertical/
        // date palm/vineyard, funeral service, cemetery,
        // hearing aid/oxygen supply, blood donation,
        // imaging center, speech therapy, addiction
        // treatment, dairy/meat/poultry processing, oil
        // mill, online/whatsapp/telegram orders) and
        // transliterations (mistri, nai haircut, chai
        // khana, sabzi/miveh mandi, gawdari, dehqani,
        // kisht, pohanzai, kurs english, ruksati, dakhl o
        // kharj, masarif/kharch khana, kiraya/ajara/zamin/
        // khana foroshi, rangmali, barq kari, lola kashi).
        // Misspellings are covered by fuzzy-constituent
        // matching and the length-5 single-word fuzzy set,
        // X-foroshi transliterations by ForoshiNounKinds,
        // Pashto oblique forms by PhraseMatches variants,
        // and non-database idioms by IsNonDatabaseIdiom.
        private static readonly Dictionary<string, string[]>
            CatalogueTermPhrases =
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                { "zakat", new[] { "زکات", "zakat", "خیریه", "خیرات", "charity", "donations", "یتیم خانه", "دارالایتام", "اعانه", "کمک بشردوستانه", "orphanage", "سره میاشت", "هلال احمر", "خانه سالمندان", "موسسه خیریه", "بنیاد خیریه", "old age home", "جومات مرسته" } },
                { "insurance", new[] { "بیمه", "insurance", "تکافل", "bima" } },
                { "university_exams", new[] { "پوهنتون", "امتحان", "نمرات", "آموزشگاه", "کورس آموزشی", "زده کړه", "university", "course", "کودکستان", "وړکتون", "kindergarten", "آموزش زبان", "تدریس خصوصی", "پرورشگاه", "نرسری اطفال", "مکتب رانندگی", "tutoring", "language institute", "language school", "driving school", "daycare", "انستیتوت", "پوهنځی", "مهد کودک", "آموزش رانندگی", "کورس کمپیوتر", "آموزش کمپیوتر", "دارالمعلمین", "محصل", "شاګرد", "ښوونکی", "زده کوونکی", "pohantun", "دارالحفاظ", "computer institute", "institute", "کانکور", "دارالعلوم", "دانشگاه خصوصی", "کورس انگلیسی", "کلاس ریاضی", "آموزشگاه زبان", "مدرسه دینی", "training center", "language center", "computer course", "exam center", "training centre", "language centre", "کورس ریاضی", "کورس", "تدریس قرآن", "حفظ قرآن", "music academy", "art school", "pohanzai", "kurs english", "private school", "music school" } },
                // عسل/honey alone is a product a shop sells (دکان عسل
                // فروشی is a shop, not an apiary); کندو/زنبور/hive
                // name the keeping itself. Token expansion still
                // reaches beekeeping from a bare عسل request.
                { "beekeeping", new[] { "زنبورداری", "زنبور", "کندو", "hive", "kando", "zanboor", "زنبور عسل", "zanboordari", "شاتو مچۍ", "مچۍ ساتنه" } },
                { "poultry", new[] { "مرغداری", "چرګان", "هګۍ", "poultry", "chicken", "egg", "مرغ تخم", "فارم مرغ", "broiler", "layer farm", "مرغ تخمی", "murghdari", "خوراکه مرغ", "مرغ دار", "بوقلمون", "کبوتر داری", "شترمرغ", "بلدرچین", "مرغابی", "چرګانو" } },
                { "livestock", new[] { "مالداری", "مواشی", "گاوداری", "dairy", "پسونه", "غواګانې", "څاروي", "غوا", "شیدې", "فارم گاو", "بز داری", "گوسفند داری", "ماهی پروری", "فارم ماهی", "د کبانو فارم", "goat farm", "fish farm", "horse stable", "sheep", "اسب داری", "شتر داری", "فارم بز", "گاو شیری", "maldaari", "دامداری", "پرورش ماهی", "علوفه", "چوپان", "شبان", "گاو دار", "پشم فروشی", "خوراکه حیوانات", "مال بازار", "بازار مواشی", "animal feed shop", "cattle farm", "پرواربندی", "بره فروشی", "پسونو", "فارم شتر", "فارم اسب", "د اسونو فارم", "د اوښانو فارم", "horse riding", "camel farm", "gawdari" } },
                { "farming", new[] { "دهقانی", "زراعت", "باغداری", "دهقان", "کښت", "غنم", "greenhouse", "orchard", "گلخانه", "باغ", "زعفران", "ابریشم", "قوریه", "نهال فروشی", "کود کیمیاوی", "کود فروشی", "plant nursery", "saffron", "fertilizer", "pesticide", "باغبانی", "پرورش قارچ", "zaraat", "ziraat", "baghdari", "baghban", "نهالستان", "فارم قارچ", "کشمش خانه", "تخم اصلاح شده", "شبکه آبیاری", "کرنه", "seed shop", "کود حیوانی", "تخم سبزیجات", "نهال میوه فروشی", "نهال میوه", "mushroom farm", "کشت گندم", "کشت برنج", "کشت جواری", "کشت کچالو", "کشت پیاز", "کشت خربوزه", "کشت", "آبیاری قطره ای", "تخم گندم", "د ورېښمو چینجي", "ورېښم", "silkworm farm", "hydroponic farm", "vertical farm", "date palm farm", "grape vineyard", "vineyard", "dehqani", "kisht" } },
                { "warehouse", new[] { "گدام", "تحویلخانه", "انبار", "موجودی انبار", "warehouse", "سردخانه", "cold storage", "ګدام", "warehose", "gudam", "سیلو", "grain storage", "cold store", "سړه خونه", "انبارداری", "وریژو ګدام" } },
                { "wholesale", new[] { "عمده فروشی", "wholesale", "صادرات", "صادراتی", "واردات", "توزیع کننده", "distributor", "dried fruit export", "import trading", "export", "trading company", "اتاق تجارت", "توزیع مویرگی", "پخش عمده", "شرکت تجارتی", "sabzi mandi", "miveh mandi", "پخش مواد غذایی" } },
                { "hotel", new[] { "هوتل", "مهمانخانه", "guesthouse", "هوټل", "مسافرخانه", "هتل", "guest house", "مهمانسرا", "اقامتگاه", "مېلمستون", "mehmankhana", "musafir khana", "mehmaan khana", "hostel", "motel" } },
                { "hospital", new[] { "شفاخانه", "روغتون", "بیمارستان", "زایشگاه", "آمبولانس", "بخش عاجل", "شفاخنه", "hospitel", "shafakhana", "rogtun", "hospital", "عملیات خانه" } },
                { "clinic", new[] { "معاینه خانه", "patient", "کلینیک دندان", "دندان", "مرکز صحی", "سونوگرافی", "فیزیوتراپی", "روانشناسی", "قابله", "طب سنتی", "حجامت", "روغتیايي مرکز", "د غاښونو کلینیک", "dental", "eye clinic", "health center", "health centre", "medical center", "physiotherapy", "psychology", "midwife", "کلینک", "ناروغان", "ډاکټر", "ډاکتر", "dental clinic", "clinik", "دندانپزشکی", "چشم پزشکی", "مرکز واکسین", "مرکز تداوی", "مرکز توانبخشی", "گفتار درمانی", "طب سوزنی", "speech therapy", "addiction treatment", "rehabilitation center", "ultrasound clinic" } },
                { "rent_real_estate", new[] { "ځمکې خرڅلاو", "کرایه کور", "کرایه خانه", "کرایه دکان", "کرایه مغازه", "کرایه آپارتمان", "کور کرایه", "املاک", "real estate", "زمین فروشی", "خانه گروی", "گروی خانه", "آپارتمان فروشی", "اجاره خانه", "اجاره دکان", "اجاره مغازه", "اجاره آپارتمان", "رهن و اجاره", "خرید و فروش خانه", "دکان کرایه", "دوکان کرایه", "خانه کرایه", "آپارتمان کرایه", "مغازه کرایه", "ځمکه خرڅلاو", "خانه فروشی", "بنگاه معاملات", "property management", "apartment rental", "ځمکې کرایه", "property dealer", "coworking space", "office rental", "shop rental", "د کورونو خرڅلاو", "کورونو خرڅلاو", "kiraya dokan", "kiraya khana", "ajara khana", "zamin foroshi", "khana foroshi" } },
                { "gym", new[] { "کلپ ورزشی", "جیم", "بدنسازی", "gym", "باشگاه ورزشی", "fitness club", "استخر", "فوتسال", "swimming pool", "futsal", "تکواندو", "کریکت", "بزکشی", "football club", "cricket team", "cricket club", "martial arts", "yoga studio", "والیبال", "بسکتبال", "karate", "boxing club", "swimming club", "tennis club", "کاهش وزن", "فوتبال", "football academy", "swimming academy", "chess club", "snooker club", "billiards hall", "bowling alley" } },
                { "veterinary", new[] { "وترنری", "واکسین حیوانات", "پت شاپ", "pet shop", "animal vaccination", "veterinary", "animal clinic", "pet clinic", "animal hospital", "pet hospital", "حیوان خانگی", "حیوانات خانگی", "کلینیک حیوانی", "شفاخانه حیوانات", "دواخانه حیوانی", "pet store", "animal shelter", "pet grooming", "zoo tickets", "aquarium fish", "pet boarding" } },
                { "tax", new[] { "مالیه", "مالیات", "تکس", "tax", "گمرک", "گمرکی", "ګمرک", "customs", "malia", "gumruk", "ټکس" } },
                { "savings", new[] { "پس انداز", "savings", "کوپراتیف", "د سپما حساب", "سپما" } },
                { "budget", new[] { "بودجه", "budget" } },
                { "accounting", new[] { "حسابداری", "accounting", "دفتر حسابات", "حسابرسی", "audit firm" } },
                { "loans", new[] { "قرضه", "وام", "قسط", "loan", "loans", "microfinance", "credit union", "قرضه کوچک", "قرض الحسنه", "صندوق قرضه" } },
                { "debt", new[] { "قرض", "قرضداری", "باقیات", "پور", "debt", "qarz" } },
                { "manufacturing_quality", new[] { "فابریکه", "تولیدی", "factory", "manufacturing", "production quality", "خشت پزی", "قالین بافی", "صنایع دستی", "آسیاب", "صابون سازی", "چرم سازی", "د غالۍ اوبدل", "flour mill", "brick kiln", "carpet weaving", "handicrafts", "روغن کشی", "نساجی", "رنگرزی", "قالین باف", "خشت پز", "کشتارگاه", "مسلخ", "کارتن سازی", "شمع سازی", "ریخته گری", "پنبه پاک کنی", "کارخانه", "سنگبری", "آجر پزی", "سفالگری", "نوشابه سازی", "textile mill", "rice mill", "slaughterhouse", "tannery", "garment factory", "قالب سازی", "پلاستیک سازی", "نایلون سازی", "بوتل سازی", "شامپو سازی", "عطر سازی", "رنگ سازی صنعتی", "چسب سازی", "اسفنج سازی", "تشک سازی", "بالشت سازی", "کمپل بافی", "جوراب بافی", "دستکش بافی", "شال بافی", "پتو بافی", "گلیم بافی", "نمد بافی", "د خښتو داش", "خښتو داش", "dairy processing", "meat processing", "poultry processing", "poultry processing plant", "oil mill" } },
                { "construction_costing", new[] { "ساختمانی", "تعمیراتی", "ساختمان سازی", "construction", "آهن فروشی", "چوب فروشی", "کاشی", "سرامیک", "حفر چاه", "سیمان فروشی", "خشت فروشی", "ریگ و جغل", "جغل فروشی", "گچ کاری", "کاشی کاری", "سنگ کاری", "چاه کنی", "hardware store", "cement shop", "steel shop", "timber shop", "سنگ فروشی", "گچ فروشی", "سیخ گول فروشی", "تخته فروشی", "گچ کار", "سنگ کار", "چاه کن", "چاه عمیق", "پیمانکاری", "آهن آلات", "مصالح ساختمانی", "building contractor", "cement store", "ahan foroshi", "siman foroshi", "سرک سازی", "پل سازی", "hardware shop", "tile shop", "marble shop", "timber store", "brick shop", "road construction", "bridge construction", "دفتر مهندسی", "نقشه ساختمان", "کرایه ماشین آلات", "د سمنټو دوکان", "سمنټ", "اوسپنه", "لرګي", "د څاه کیندل", "څاه کیندل", "د سرک جوړول", "سرک جوړول", "د پل جوړول", "پل جوړول", "د ودانۍ جوړول", "ودانۍ جوړول", "chob foroshi", "khisht foroshi", "sang foroshi", "kashi foroshi" } },
                { "bank_reconciliation", new[] { "تطبیق بانکی", "bank reconciliation", "بانکداری" } },
                { "ecommerce", new[] { "واتساپ", "آنلاین فروشی", "فروش آنلاین", "فروشگاه آنلاین", "دکان آنلاین", "online store", "online shop", "ecommerce", "e commerce", "سفارش آنلاین", "اپلیکیشن سفارش", "online orders", "website orders", "online ordering", "instagram shop", "facebook shop", "grocery delivery", "online pharmacy", "online clothing", "whatsapp orders", "telegram shop", "telegram orders" } },
                { "electronics", new[] { "الکترونیک", "الکترونیکی", "electronics", "computer", "کمپیوتر فروشی", "لپتاپ", "سولر", "پنل خورشیدی", "لمریزه برېښنا", "یخچال فروشی", "کولر فروشی", "solar panel", "لوازم خانگی", "لوازم برقی", "جنراتور فروشی", "دوربین مداربسته", "لپ تاپ فروشی", "پرینتر فروشی", "تلویزیون فروشی", "ماشین لباسشویی", "ماشین لباس شویی", "computer shop", "laptop shop", "appliance store", "generator shop", "cctv", "برق خورشیدی", "laptop store", "solar shop", "کمپیوټر", "یخچال پلورنځی", "camera shop", "air conditioner", "refrigerator", "kitchen appliances", "home appliances", "وسایل صوتی", "صوتی و تصویری", "نصب آنتن", "آنتن تلویزیون", "تلویزیون دوکان", "د برېښنايي توکو دوکان", "برېښنايي توکي", "یخچالونو دوکان", "یخچال دوکان" } },
                { "auto_parts", new[] { "پرزه جات", "پرزه فروشی", "پرزه", "پرزې", "د موټرو پرزې", "تایر فروشی", "tyre", "tire shop", "پنچرگیری", "باطری فروشی", "باطری موتر", "روغن موتر", "لوازم یدکی", "برق موتر", "battery shop", "oil change", "تایر و رینگ موتر", "تایر و رینگ", "رینگ موتر", "شیشه موتر", "باطری سازی", "spare parts", "car accessories", "engine oil", "دینام سازی", "آپارات تایر", "بالانس تایر", "تعویض روغن موتر", "د ټایرونو دوکان", "ټایر", "د بېټرۍ دوکان", "بېټرۍ", "د موټر پرزو پلورنځی" } },
                { "project_management", new[] { "مدیریت پروژه", "project management", "جلسات شرکت", "صورت جلسه" } },
                { "investment", new[] { "سرمایه گذاری", "investment", "ارز دیجیتال", "بیت کوین", "crypto", "بورس", "stock brokerage", "brokerage" } },
                { "event_wedding", new[] { "عروسی", "تالار عروسی", "واده", "عکاسی", "استودیو عکس", "photo studio", "photography", "wedding hall", "خیمه کرایه", "وسایل مجالس", "حنابندان", "لباس عروس", "video production", "wedding planner", "event planner", "سالون کنفرانس", "فیلمبرداری", "گل آرایی", "cinema", "wedding dress", "banquet hall", "tent rental", "ودونو تالار", "دیکوریشن عروسی", "نورپردازی مجالس", "صدابرداری مجالس", "اجاره وسایل عروسی", "funeral service", "theatre tickets", "concert tickets", "exhibition stall", "conference hall", "meeting room rental", "wedding videography", "videography", "dj service", "sound system rental", "chair table rental", "amusement park", "د ودونو سالون", "ودونو سالون" } },
                { "hr_recruitment", new[] { "استخدام", "recruitment", "hiring", "شرکت امنیتی", "security company", "guard company", "مدیریت منابع بشری", "منابع بشری", "منابع انسانی", "ارزیابی عملکرد", "آموزش کارمندان" } },
                { "laundry", new[] { "لباس شویی", "خشک شویی", "کالاشویی", "لباسشویی", "laundry", "اتوشویی", "قالین شویی", "موکت شویی", "dry cleaning", "پرده شویی", "اتو کشی", "خشکشویی", "ironing service", "carpet cleaning", "د جامو مینځلو دوکان", "مینځلو", "مینځل", "د قالینو مینځل", "قالینو مینځل" } },
                { "gold_shop", new[] { "جواهرات", "jewellery", "jewelry", "karat", "سره زر", "نقره فروشی", "الماس فروشی", "gold shop", "jewelery", "د سرو زرو", "جواهر سازی", "سنگ قیمتی", "silver shop", "diamond shop", "د سپینو زرو دوکان", "سپینو زرو", "سپین زر" } },
                { "fuel_station", new[] { "پطرول", "nozzle", "د تېلو پمپ", "پمپ", "سیلندر گاز", "گاز فروشی", "fuel station", "petrol pump", "gas station", "د تېلو هټۍ", "تیل خاک", "ډیزل", "gas cylinder", "lpg cylinder", "د ګازو پلورنځی", "ګازو پلورنځی" } },
                { "attendance_payroll", new[] { "تنخواه", "حاضری", "حقوق کارمندان", "حقوق ماهانه", "salary", "wages", "حاضرۍ", "government payroll", "attendence", "payrol", "attendance", "payroll", "salaries", "attendance register", "salary sheet", "payroll sheet", "ruksati" } },
                { "afghanistan_occupations", new[] { "مشاغل", "طبقه بندی مشاغل", "isco", "job classification", "occupation classification", "occupations" } },
                { "clothing", new[] { "clothing", "clothes", "جامو دوکان", "لباس فروشی", "پوشاک", "کلاه فروشی", "چادر فروشی", "حجاب فروشی", "پارچه فروشی", "تکه فروشی", "پیراهن تنبان", "جامو پلورنځی", "clothing shop", "clothes shop", "clothes store", "clothing store", "جامو هټۍ", "مانتو فروشی", "روسری فروشی", "bridal shop", "fabric store", "fashion design" } },
                // Kinds whose English/Dari name token alone
                // scored under the threshold (fixed assets
                // register, procurement tenders) or that
                // AfghanIntent names only in a longer form
                // (ثبت اسناد دولتی مراجعین retrieved nothing).
                { "assets_procurement", new[] { "fixed asset", "procurement" } },
                { "government_registers", new[] { "ثبت اسناد", "اسناد دولتی", "petition", "تذکره", "نکاح", "ثبت تولد", "ثبت وفات", "جواز کسب", "شاروالی", "ښاروالۍ", "municipality", "ariza", "tazkira", "shahrwali", "ولسوالی", "قوماندانی امنیه", "ثبت نام مراجعین", "ثبت احوال", "مدیریت ترافیک", "راجستر مراجعین", "passport office", "traffic department", "قباله", "ثبت شرکت", "جواز تجارت", "ثبت زمین", "پولیس حوزه", "پولیس", "احصائیه", "cemetery", "احوال ثبت" } },
                // Cycle-3 audit misses: whole Dari domains
                // retrieved nothing (فاکتور, انبار, تذکره) or
                // the wrong neighbour (بودجه پروژه -> budget,
                // هزینه شخصی -> budget, کرایه دکان -> shop).
                { "project_budget", new[] { "بودجه پروژه", "هزینه پروژه", "project budget" } },
                { "invoicing", new[] { "فاکتور", "صورتحساب", "invoice", "invoicing" } },
                { "crm_sales", new[] { "crm", "پیگیری مشتریان", "مدیریت مشتریان", "پیگیری مشتری", "بازاریابی", "نمایندگی فروش", "فروش تلفنی", "marketing", "sales representative", "telemarketing", "خدمات مشتری", "customer service", "call center", "مرکز تماس", "advertising agency", "billboard rental" } },
                { "inventory", new[] { "موجودی جنس", "شمارش موجودی", "inventory", "inventry" } },
                { "it_assets_helpdesk", new[] { "تیکت پشتیبانی", "پشتیبانی تخنیکی", "helpdesk", "تجهیزات آی تی", "شبکه کمپیوتری", "سرور", "نرم افزار", "پشتیبانی مشتریان", "network", "server", "software", "customer support", "انترنت فروشی", "internet cafe", "internet service", "گیم نت", "کافی نت", "خدمات کمپیوتری", "internet provider", "کمپیوتر ترمیم", "تعمیر کمپیوتر", "فایبر نوری", "laptop repair", "web design", "gaming cafe", "د کمپیوټر ترمیم", "کمپیوټر ترمیم" } },
                { "maintenance", new[] { "نگهداری ماشین", "سرویس ماشین آلات", "maintenance", "ترمیم یخچال", "ترمیم کولر", "برق کاری", "لوله کشی", "ترمیم جنراتور", "ترمیم تراکتور", "پمپ آب", "د اوبو پمپ", "رنگمالی", "plumbing", "electrician", "سیم کشی", "پایپ کشی", "خدمات نظافتی", "cleaning service", "نقاشی ساختمان", "نلدوانی", "نلدوان", "رنگمال", "تلویزیون ترمیم", "ترمیم تلویزیون", "electrical service", "painting service", "cleaning company", "generator repair", "fridge repair", "washing machine repair", "pest control", "ترمیم بخاری", "ترمیم ماشین خیاطی", "ترمیم پمپ آب", "د برېښنا ترمیم", "برېښنا ترمیم", "د کور رنګول", "رنګول", "د بام ترمیم", "بام ترمیم", "rangmali", "barq kari", "lola kashi" } },
                { "personal_finance", new[] { "هزینه شخصی", "مصارف شخصی", "بودجه شخصی", "personal finance", "مصارف خانه", "خرچ خانه", "مصارف عروسی", "بودجه عروسی", "دخل و خرج شخصی", "masarif khana", "kharch khana" } },
                { "household_habit_fitness_travel", new[] { "عادت", "habit", "پیگیری وزن" } },
                { "pos", new[] { "نقطه فروش", "صندوق فروش", "pos" } },
                { "bakery", new[] { "نانوایی", "نانوايي", "bakery", "نان فروشی", "شیرینی فروشی", "شیرینی پزی", "قنادی", "نانبایی", "pastry", "confectionery", "ډوډۍ", "bakary", "nanbai", "کیک پزی", "حلوا پزی", "نان پز", "nan foroshi", "کلچه پزی", "کیک فروشی", "cake shop", "خواږه پلورنځی", "donut shop" } },
                { "tailoring", new[] { "خیاطی", "خیاطي", "tailoring", "خیمه دوزی", "پرده دوزی", "گلدوزی", "embroidery", "stitching", "tailor shop", "khayati", "tailor", "خیاط", "خیاطۍ", "درزی", "ګنډل", "مزون", "چرم دوزی", "بکس دوزی", "کیف دوزی", "کلاه دوزی", "واسکت دوزی", "پیراهن دوزی", "یونیفورم دوزی", "روتختی دوزی", "لحاف دوزی", "تشک دوزی", "خیاتی", "د جامو ګنډلو دوکان" } },
                { "salon", new[] { "سلمانی", "سلماني", "آرایشگاه", "salon", "ناخن", "barber shop", "salmani", "صالون آرایشی", "سلمان", "سلمانۍ", "saloon", "نایی", "پیرایشگاه", "beauty parlour", "beauty parlor", "makeup artist", "hair salon", "nail salon", "spa massage", "bridal makeup", "henna artist", "mehndi artist", "nai haircut" } },
                { "library", new[] { "کتابخانه", "library", "کتابتون", "libary", "kitabkhana", "نمایشگاه کتاب", "book club" } },
                { "lab", new[] { "لابراتوار", "laboratory", "بانک خون", "د وینې بانک", "blood bank", "ایکسری", "آزمایشگاه", "رادیولوژی", "x ray", "xray", "x ray center", "x ray centre", "diagnostic centre", "diagnostic center", "pathology lab", "مرکز تشخیصیه", "تشخیصیه طبی", "سی تی اسکن", "ام آر آی", "ماموگرافی", "blood donation", "imaging center" } },
                { "printing", new[] { "چاپخانه", "printing", "فوتوکاپی", "چاپخونه", "تابلو سازی", "photocopy", "sign making", "chapkhana", "مهر سازی", "لوحه سازی", "چاپ بنر", "استیکر چاپی", "چاپ استیکر", "صحافی", "انتشارات", "دارالنشر", "publishing house", "magazine publishing", "د چاپ مطبعه", "مطبعه" } },
                { "workshop", new[] { "ورکشاپ", "د موټرو ورکشاپ", "workshop", "ولدینگ", "جوشکاری", "نجاری", "carpentry", "welding", "آهنگری", "مسگری", "تراشکاری", "موتر شویی", "شیشه بری", "کفش دوزی", "بایسکل سازی", "فرنیچر سازی", "کوچ سازی", "گاراژ", "bicycle repair", "موتر خراب", "کلید سازی", "قفل سازی", "شیشه فروشی", "دروازه سازی", "car repair", "پنجره سازی", "آلومینیوم کاری", "کلید ساز", "قفل ساز", "کفش دوز", "repair shop", "کارواش", "صافکاری", "تعمیرگاه موتر", "car wash", "auto repair", "glass shop", "حلبی سازی", "رادیاتور سازی", "صندلی دوزی", "shoe repairing", "locksmith", "سیم پیچی", "گیربکس سازی", "انجین سازی", "رنگ سازی موتر", "اگزاست سازی", "جلو بندی", "آیینه سازی", "قاب سازی", "الماری سازی", "کرکره سازی", "کفش سازی", "صندل سازی", "چپلی سازی", "د بوټانو جوړول", "بوټانو جوړول", "mistri", "motorcycle repair", "سیم پیچی موتور", "قاب سازی عکس" } },
                { "transport", new[] { "ترانسپورت", "باربری", "transport", "آژانس مسافرتی", "تکت هواپیما", "سفر اجنسي", "travel agency", "ګاډو کرایه", "موټر کرایه", "تکسی", "ټکسي", "پارکینگ", "آژانس حج", "حج و عمره", "taxi", "parking", "ویزه پاسپورت", "ویزه و پاسپورت", "خدمات ویزه", "موتر کرایه", "car rental", "لوژستیک", "logistics", "visa services", "آژانس هواپیمایی", "کرایه لاری", "اداره پست", "پست سریع", "tour operator", "bus company", "truck rental", "post office", "delivery service", "courier service", "fleet management", "شرکت هوایی", "موتر لاین", "لاین مسافربری", "بس شهری", "تکت طیاره", "freight forwarding", "airline", "rent a car", "water tanker", "انتقال اسباب", "اسباب کشی", "کرایه کانتینر", "bus terminal", "railway tickets", "shipping company", "moving company", "د موټرو کرایه", "موټرو کرایه", "د بسونو شرکت", "بسونو شرکت", "د بار وړلو شرکت", "بار وړلو", "د حج او عمرې دفتر", "حج او عمره", "د ویزې دفتر", "ویزې دفتر", "kiraya motor" } },
                { "pharmacy", new[] { "دواخانه", "درملتون", "pharmacy", "درملو", "درمل", "عطاری", "herbal medicine", "دواخنه", "pharmasy", "darmaltun", "درمل پلورنځی", "drug store", "drugstore", "chemist", "medical store", "medicine shop", "dawai foroshi", "adwiya", "تجهیزات طبی", "medical equipment", "farmacy", "سمعک فروشی", "سمعک", "اکسیجن طبی", "hearing aid", "oxygen supply", "سرافی" } },
                { "restaurant", new[] { "رستورانت", "چایخانه", "restaurant", "teahouse", "کافی شاپ", "قهوه خانه", "coffee shop", "پیتزا فروشی", "برگر فروشی", "جوس فروشی", "pizza", "food delivery", "juice shop", "کبابی", "سمبوسه فروشی", "بولانی فروشی", "آبمیوه فروشی", "آب میوه فروشی", "غذاخوری", "کافه", "resturant", "رستورنت", "کیترینگ", "chaykhana", "chaye khana", "restraunt", "fast food", "kebab shop", "catering service", "catering", "منتو فروشی", "آش فروشی", "کباب خانه", "juice bar", "coffee house", "burger shop", "smoothie bar", "shisha cafe", "hookah lounge", "د کباب دوکان", "کباب دوکان", "chai khana", "tea house" } },
                { "cashbook", new[] { "دفتر نقدی", "cashbook", "cash book", "daftar naqdi", "عواید و مصارف", "دخل و خرج", "برشنا", "بل برق", "بل آب", "آبرسانی", "currency exchange", "money changer", "electricity bill", "water bill", "برېښنا بل", "اوبو بل", "پیسو تبادله", "موبایل مانی", "dakhl o kharj" } },
                { "correspondence", new[] { "وارده و صادره", "دوسیه", "آرشیف", "law office", "court case", "دفتر وکالت", "وکالت دفتر", "موکلان", "دارالترجمه", "ترجمه اسناد", "د ژباړې دفتر", "محکمه", "translation", "مشوره حقوقی", "دفتر حقوقی", "موکل", "دفتر اسناد رسمی", "څارنوالی", "law firm", "legal services", "notary office", "دادگاه", "news agency" } },
                // Cycle-8 audit: grocery/mobile_shop were the
                // only catalogue kinds with no term phrases at
                // all, so میوه فروشی/سیمکارت retrieved nothing
                // (خوراکه/موبایل are weak bare aliases only).
                { "grocery", new[] { "میوه فروشی", "سبزی فروشی", "خشکبار", "چای فروشی", "ادویه فروشی", "برنج فروشی", "آرد فروشی", "روغن فروشی", "لبنیات", "تخم مرغ فروشی", "هایپر مارکت", "بقالی", "د مېوو دوکان", "د وچو مېوو", "mini market", "tea shop", "spice shop", "dairy shop", "شکر فروشی", "نمک فروشی", "تخم فروشی", "کچالو فروشی", "پیاز فروشی", "کشمش فروشی", "بادام فروشی", "پسته فروشی", "انار فروشی", "تربوز فروشی", "شیر فروشی", "ماست فروشی", "پنیر فروشی", "خرما فروشی", "حبوبات فروشی", "لوبیا فروشی", "ترکاری فروشی", "ترکاری", "سابه پلورنځی", "مالګه", "بوره", "وریژې", "اوړه", "غوړي", "مېوو پلورنځی", "grocery shop", "food shop", "grosery", "grocery", "super market", "hyper market", "hypermarket", "superstore", "provision store", "مېوو هټۍ", "vegetable shop", "fruit shop", "mini mart", "convenience store", "miveh foroshi", "sabzi foroshi", "chai foroshi", "shir foroshi", "ادویه جات", "د خوراکي توکو دوکان", "خوراکي توکو", "د سبزیجاتو دوکان", "د چای دوکان", "چای دوکان", "د شیدو پلورنځی", "شیدو پلورنځی", "د مستو پلورنځی", "مستو", "د پنیر پلورنځی", "پنیر پلورنځی" } },
                { "mobile_shop", new[] { "سیمکارت", "لوازم موبایل", "phone repair", "mobile repair", "sim card", "تعمیر موبایل", "تعمیرات موبایل", "mobile shop", "phone shop", "mobile store", "phone store", "mobile repairing" } },
                // Cycle-7 audit: whole Dari/Pashto/English
                // domains retrieved nothing (ساعت فروشی,
                // عینک فروشی, قالین, کودکستان, دفتر وکالت,
                // املاک, نجاری, وړکتون) or the wrong neighbour
                // (درملو دوکان -> generic shop, کافی شاپ ->
                // nothing). Closest catalogue structure wins;
                // bare ساعت/قهوه idioms stay out -- phrases
                // name the business itself. Other cycle-7
                // phrases merge into their kind entries above.
                { "shop", new[] { "ساعت فروشی", "بند ساعت", "باتری ساعت", "ساعتونو", "watch repair", "عینک فروشی", "عینکو", "optical", "فرش فروشی", "قالین", "قالینو", "carpet", "قرطاسیه", "stationery", "کفش فروشی", "موتر فروشی", "مرغ فروشی", "ماهی فروشی", "رنگ فروشی", "گل فروشی", "بایسکل فروشی", "فرنیچر فروشی", "ساعت سازی", "عینک سازی", "آیسکریم فروشی", "اسباب بازی", "لوازم ورزشی", "موتورسایکل فروشی", "بخاری فروشی", "ذغال سنگ", "هیزم فروشی", "آکواریوم", "د بوټانو دوکان", "د موټرو خرڅلاو", "د کتابونو دوکان", "د غوښې دوکان", "د فرنیچرو دوکان", "bookstore", "shoe store", "flower shop", "furniture store", "car dealership", "حمام عمومی", "بستنی فروشی", "لوازم التحریر", "ظروف فروشی", "پرده فروشی", "مبل فروشی", "نسوار فروشی", "سگرت فروشی", "روزنامه فروشی", "مجله فروشی", "کتاب فروشی", "بوت فروشی", "کیف فروشی", "بکس فروشی", "گلیم فروشی", "عسل فروشی", "د غوښې پلورنځی", "موټر پلورنځی", "کتاب پلورنځی", "د بوټانو پلورنځی", "qasabi", "book shop", "stationery shop", "carpet shop", "shoe shop", "furniture shop", "watch shop", "optical shop", "butcher", "qasab", "gosht foroshi", "قصاب", "قصابۍ", "پرنده فروشی", "ساعت ترمیم", "ساعت ساز", "عینک ساز", "department store", "نمایندگی موتر", "لوازم آشپزخانه", "آشپزخانه فروشی", "حمام زنانه", "حمام مردانه", "fish market", "ketab foroshi", "rang foroshi", "gul foroshi", "kafsh foroshi", "saat foroshi", "asal foroshi", "murgh foroshi", "mahi foroshi", "furniture showroom", "carpet showroom", "paint shop", "نمایشگاه موتر", "قسابی", "ice cream parlour", "toy store", "gift store", "perfume shop", "cosmetics shop", "curtain shop", "mattress shop", "luggage shop", "bicycle shop" } },
            };

        // Request token -> catalogue structure tokens, so Dari
        // words and English synonyms reach the English
        // entity/field keys (معاش -> payroll seed, کندو -> hive,
        // staff -> employee). Lookup tries the token and its
        // Dari plural/possessive-stripped forms.
        private static readonly Dictionary<string, string[]>
            CatalogueTokenExpansion =
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                { "معاش", new[] { "payroll", "salary" } },
                { "تنخواه", new[] { "payroll", "salary" } },
                { "حقوق", new[] { "payroll", "salary" } },
                { "حاضری", new[] { "attendance", "present" } },
                { "رخصتی", new[] { "leave", "attendance" } },
                { "کارمند", new[] { "employee" } },
                { "مریض", new[] { "patient" } },
                { "داکتر", new[] { "doctor", "patient" } },
                { "طلا", new[] { "gold", "karat" } },
                { "جواهرات", new[] { "gold", "karat" } },
                { "تیل", new[] { "fuel" } },
                { "پترول", new[] { "fuel" } },
                { "پطرول", new[] { "fuel" } },
                { "دیزل", new[] { "fuel" } },
                { "دکان", new[] { "shop" } },
                { "دوکان", new[] { "shop" } },
                { "کندو", new[] { "hive" } },
                { "عسل", new[] { "hive", "beekeeping" } },
                { "زنبور", new[] { "hive", "beekeeping" } },
                { "ملکه", new[] { "queen" } },
                { "مشاغل", new[] { "occupation" } },
                { "نصاب", new[] { "nisab" } },
                { "نقره", new[] { "silver" } },
                { "شغل", new[] { "occupation" } },
                { "مهارت", new[] { "skill" } },
                { "مهمان", new[] { "guest" } },
                { "اتاق", new[] { "room" } },
                { "بستر", new[] { "bed", "ward" } },
                { "لباس", new[] { "clothing" } },
                { "سایز", new[] { "size" } },
                { "رنگ", new[] { "colour", "color" } },
                { "salary", new[] { "payroll" } },
                { "wage", new[] { "payroll", "salary" } },
                { "staff", new[] { "employee" } },
                { "honey", new[] { "hive", "beekeeping" } },
                { "bee", new[] { "hive", "beekeeping" } },
                { "jewellery", new[] { "gold" } },
                { "jewelry", new[] { "gold" } },
                { "job", new[] { "occupation" } },
                { "classification", new[] { "occupation" } },
                { "isco", new[] { "occupation" } },
                { "petrol", new[] { "fuel" } },
                { "gasoline", new[] { "fuel" } },
                { "doctor", new[] { "clinic", "patient" } },
                { "pupil", new[] { "student" } },
                { "learner", new[] { "student" } },
                { "tenant", new[] { "rent" } },
                { "landlord", new[] { "rent" } },
                { "borrower", new[] { "loan" } },
                { "شاگرد", new[] { "student" } },
                { "مستاجر", new[] { "rent" } },
            };

        // Structural tokens present in most catalogue kinds;
        // they carry no domain signal and only made generic
        // requests ("sales status date amount...") retrieve a
        // confident wrong structure.
        private static readonly HashSet<string>
            CatalogueStopTokens =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "dashboard", "summary", "report", "transaction",
                "status", "date", "note", "metric", "period",
                "category", "type", "value", "name"
            };

        // Normalized term phrases, built once: scoring used to
        // re-normalize every phrase for every recipe. Split
        // variants are the spaced/ZWNJ-split forms of a
        // single-word phrase (چای‌خانه -> "چای خانه", مرغ‌داری
        // -> "مرغ داری", سیم‌کارت -> "سیم کارت", "book store"
        // for bookstore): Normalize turns ZWNJ into a space,
        // so the whole-word match retrieved nothing for the
        // spelling users actually type. Whole-word split
        // patterns only, so مسلمانی never matches سلمانی.
        private static readonly Dictionary<string, string[]>
            CatalogueTermPhrasesNormalized = BuildNormalizedPhrases();
        // Kind -> (first word, split variant) pairs, so a
        // request only phrase-matches variants whose first
        // word it actually contains.
        private static readonly Dictionary<string,
            KeyValuePair<string, string>[]>
            CatalogueSplitPhrases = BuildSplitPhrases();
        // Single-word phrases (length >= 5) by first character,
        // for Damerau-distance-1 misspelling matches
        // (restraunt, pharamcy, warehous, رستورنت, سلمانۍ,
        // خیاتی for خیاطی): listing every typo per kind never
        // converged, and a bounded fuzzy match below
        // exact-phrase strength covers the next typo too.
        // course/patient/export are excluded: coarse/patent/
        // expert are real words at distance 1, not typos of a
        // domain, and ساختمان (building) is not a typo of
        // ساختمانی -- its fuzzy bonus outranked the exact
        // رنگمال maintenance phrase in رنگمال ساختمان. The
        // length-5 additions motel/karat/dairy/sheep are
        // excluded the same way (model/karate/diary/sleep).
        private static readonly Dictionary<char,
            KeyValuePair<string, string>[]>
            CatalogueFuzzyPhrases = BuildFuzzyPhrases();
        // Multi-word phrases for fuzzy-constituent matching:
        // a misspelled constituent word (wedding planer,
        // property managment, diagnostic centr, publishing
        // hose, تلویزون فروشی) retrieved nothing because
        // fuzzy matching only covered single-word phrases,
        // while every other word of the phrase matched
        // exactly. The exact words pin the domain, so the
        // one Damerau-1 word is safe below exact strength.
        private static readonly KeyValuePair<string, string[]>[]
            CatalogueMultiPhrases = BuildMultiPhrases();
        // Every word that appears in a term phrase, and the
        // generic exact constituents (فروشی, shop, کاری,
        // موتر, factory, hall, service) that pin no domain
        // alone. Fuzzy-constituent guards: a candidate that
        // is itself a phrase word is a real word, not a
        // typo (سازی fuzzy-matching سبزی in سیمکارت فروشی
        // فعال سازی, کشی matching کاشی, رنگ matching رینگ,
        // منتو matching مانتو, کیک matching کیف, tile
        // matching tire, پرزه matching پرده), and beside
        // only generic exact words a short candidate is a
        // real word too (نمره matching نقره, پخته matching
        // پسته); long candidates beside generic exact
        // words stay (generater/moblie/computr shop,
        // garmet factory, banqet hall, تلویزون فروشی).
        private static readonly HashSet<string>
            CataloguePhraseWords = BuildPhraseWords();
        private static readonly HashSet<string>
            GenericExactWords =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "فروشی", "کاری", "موتر", "خانه", "دفتر",
                "شرکت", "مرکز", "کلینیک", "دکان", "دوکان",
                "پلورنځی", "دوزی", "سازی", "کشی", "داری",
                "پزی", "بافی", "و", "د", "او",
                "shop", "store", "factory", "hall",
                "service", "company", "center", "centre",
                "school", "clinic", "hospital", "market",
                "agency", "office", "rental", "repair",
                "farm", "club", "academy", "institute",
                "course"
            };
        // Transliterated X-foroshi selling compounds: the
        // noun names the kind (naqra/almas gold, simkart/
        // mobil mobile, gandum/berenj/ard grocery), like
        // Dari X فروشی. Listing every noun+foroshi phrase
        // never converged (cycle-11 added fifteen, the
        // next audit found thirty more); the noun map plus
        // the foroshi suffix covers the pattern.
        private static readonly Dictionary<string, string>
            ForoshiNounKinds =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "naqra", "gold_shop" },
                { "almas", "gold_shop" },
                { "simkart", "mobile_shop" },
                { "mobil", "mobile_shop" },
                { "laptop", "electronics" },
                { "computer", "electronics" },
                { "solar", "electronics" },
                { "fridge", "electronics" },
                { "tv", "electronics" },
                { "motor", "shop" },
                { "battery", "auto_parts" },
                { "gaz", "fuel_station" },
                { "chob", "construction_costing" },
                { "khisht", "construction_costing" },
                { "sang", "construction_costing" },
                { "kashi", "construction_costing" },
                { "gandum", "grocery" },
                { "berenj", "grocery" },
                { "ard", "grocery" },
                { "roghan", "grocery" },
                { "shakkar", "grocery" },
                { "namak", "grocery" },
                { "kachaloo", "grocery" },
                { "pyaz", "grocery" },
                { "khorma", "grocery" },
                { "lobia", "grocery" },
                { "tokhm", "grocery" },
                { "mast", "grocery" },
                { "panir", "grocery" },
                { "labaniyat", "grocery" },
                { "khoshkbar", "grocery" },
                { "keshmesh", "grocery" },
                { "badam", "grocery" },
                { "pista", "grocery" },
                { "anar", "grocery" },
                { "tarboz", "grocery" },
                { "seb", "grocery" },
                { "angoor", "grocery" },
                { "kharboza", "grocery" },
            };

        private static Dictionary<string, string[]>
            BuildNormalizedPhrases()
        {
            var built = new Dictionary<string, string[]>(
                StringComparer.Ordinal);
            foreach (var pair in CatalogueTermPhrases)
            {
                var phrases = new string[pair.Value.Length];
                for (int i = 0; i < phrases.Length; i++)
                    phrases[i] = AfghanIntent.Normalize(pair.Value[i]);
                built[pair.Key] = phrases;
            }
            return built;
        }

        private static Dictionary<string,
            KeyValuePair<string, string>[]>
            BuildSplitPhrases()
        {
            var built = new Dictionary<string,
                KeyValuePair<string, string>[]>(
                StringComparer.Ordinal);
            foreach (var pair in CatalogueTermPhrasesNormalized)
            {
                var variants =
                    new List<KeyValuePair<string, string>>();
                foreach (string phrase in pair.Value)
                {
                    if (phrase.IndexOf(' ') >= 0 ||
                        phrase.Length < 5) continue;
                    for (int cut = 2; cut <= phrase.Length - 2;
                         cut++)
                        variants.Add(
                            new KeyValuePair<string, string>(
                                phrase.Substring(0, cut),
                                phrase.Substring(0, cut) + " " +
                                phrase.Substring(cut)));
                }
                if (variants.Count > 0)
                    built[pair.Key] = variants.ToArray();
            }
            return built;
        }

        private static Dictionary<char,
            KeyValuePair<string, string>[]>
            BuildFuzzyPhrases()
        {
            var excluded = new HashSet<string>(
                StringComparer.Ordinal)
                { "course", "patient", "export",
                  "motel", "karat", "dairy", "sheep",
                  AfghanIntent.Normalize("ساختمانی") };
            var byFirst = new Dictionary<char,
                List<KeyValuePair<string, string>>>();
            foreach (var pair in CatalogueTermPhrasesNormalized)
                foreach (string phrase in pair.Value)
                {
                    if (phrase.IndexOf(' ') >= 0 ||
                        phrase.Length < 5 ||
                        excluded.Contains(phrase)) continue;
                    List<KeyValuePair<string, string>> list;
                    if (!byFirst.TryGetValue(phrase[0], out list))
                        byFirst[phrase[0]] = list =
                            new List<KeyValuePair<string, string>>();
                    list.Add(new KeyValuePair<string, string>(
                        pair.Key, phrase));
                }
            var built = new Dictionary<char,
                KeyValuePair<string, string>[]>();
            foreach (var pair in byFirst)
                built[pair.Key] = pair.Value.ToArray();
            return built;
        }

        private static KeyValuePair<string, string[]>[]
            BuildMultiPhrases()
        {
            var built =
                new List<KeyValuePair<string, string[]>>();
            foreach (var pair in CatalogueTermPhrasesNormalized)
                foreach (string phrase in pair.Value)
                    if (phrase.IndexOf(' ') >= 0)
                        built.Add(
                            new KeyValuePair<string, string[]>(
                                pair.Key, phrase.Split(' ')));
            return built.ToArray();
        }

        private static HashSet<string> BuildPhraseWords()
        {
            var words = new HashSet<string>(
                StringComparer.Ordinal);
            foreach (var pair in CatalogueTermPhrasesNormalized)
                foreach (string phrase in pair.Value)
                    foreach (string word in phrase.Split(' '))
                        words.Add(word);
            return words;
        }

        // Damerau distance <= 1: one substitution, insertion,
        // deletion or adjacent transposition. Same first
        // character is required by the caller, so مسلمانی
        // (insertion into سلمانی) can never fuzzy-match.
        private static bool EditDistanceOne(string a, string b)
        {
            if (Math.Abs(a.Length - b.Length) > 1) return false;
            if (a.Length == b.Length)
            {
                int first = -1, second = -1;
                for (int i = 0; i < a.Length; i++)
                    if (a[i] != b[i])
                    {
                        if (first < 0) first = i;
                        else if (second < 0) second = i;
                        else return false;
                    }
                if (first < 0) return true;
                if (second < 0) return true;
                return second == first + 1 &&
                       a[first] == b[second] &&
                       a[second] == b[first];
            }
            string longer = a.Length > b.Length ? a : b;
            string shorter = a.Length > b.Length ? b : a;
            int at = 0;
            while (at < shorter.Length &&
                   longer[at] == shorter[at]) at++;
            return longer.Substring(at + 1) ==
                   shorter.Substring(at);
        }

        /// <summary>
        /// Top-k retrieval over the 1,464-type catalogue seeds.
        /// The seeds are unverified with no template, so the
        /// proven-only paths above (PromptHint, AdviseForRequest,
        /// similar-shape AdviseForSpec) could never surface them:
        /// the catalogue was write-only. This ranks catalogue
        /// kinds for the user's own words — alias-precise kind,
        /// detected template, known domain, fallback, whole-word
        /// Dari/English domain terms, then IDF-weighted
        /// kind/entity/field token overlap over stemmed,
        /// synonym-expanded request tokens — and renders at most
        /// CatalogueTopK structures inside MaxCatalogueHintChars,
        /// labelled unverified so the model adapts rather than
        /// copies. Null when nothing clears the threshold, so an
        /// unrelated or merely generic request's prompt is
        /// unchanged. Measured by RetrievalQualityLaneTests:
        /// Dari/English shop, fuel, gold, payroll, attendance,
        /// clinic, beekeeping and ISCO prompts, spelling and
        /// synonym variants, and unknown domains.
        /// </summary>
        public static string CatalogueHint(string requestText,
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            if (string.IsNullOrWhiteSpace(requestText))
                return null;
            string normalized =
                AfghanIntent.Normalize(requestText);
            if (normalized.Length == 0) return null;
            if (IsNonDatabaseIdiom(normalized)) return null;
            var requestTokens = ExpandRequestTokens(normalized);
            var detected = AfghanIntent.Detect(
                DetectText(normalized));
            string templateKind = null;
            if (detected.Template != null &&
                !CatalogueKindByTemplate.TryGetValue(
                    detected.Template, out templateKind))
                templateKind = detected.Template;
            string fallbackKind = detected.Template == null
                ? detected.FallbackTemplate : null;
            string domainKind = null;
            if (detected.DomainFa != null)
                CatalogueKindByDomain.TryGetValue(
                    detected.DomainFa, out domainKind);
            string aliasKind = null;
            if (detected.MatchedAlias != null)
                CatalogueKindByAlias.TryGetValue(
                    AfghanIntent.Normalize(detected.MatchedAlias),
                    out aliasKind);
            bool genericShop = detected.MatchedAlias != null &&
                GenericShopAliases.Contains(
                    AfghanIntent.Normalize(detected.MatchedAlias));
            bool weakBare = detected.MatchedAlias != null &&
                WeakBareAliases.Contains(
                    AfghanIntent.Normalize(detected.MatchedAlias));
            // A veterinary clinic/hospital is veterinary, not
            // the human clinic its کلینیک/veterinary-clinic
            // wording detects as: the specialization phrase
            // replaces the template bonus like an alias kind.
            // A hotel that mentions its restaurant is still a
            // hotel when rooms/guests are the subject (هوتل
            // رستورانت مهمان اتاق retrieved restaurant at
            // template strength over the hotel phrase).
            if (aliasKind == null &&
                (PhraseMatches(" " + normalized + " ",
                     AfghanIntent.Normalize("هوتل")) ||
                 PhraseMatches(" " + normalized + " ",
                     AfghanIntent.Normalize("مهمانخانه"))) &&
                (PhraseMatches(" " + normalized + " ",
                     AfghanIntent.Normalize("اتاق")) ||
                 PhraseMatches(" " + normalized + " ",
                     AfghanIntent.Normalize("مهمان"))))
                aliasKind = "hotel";
            // حاضری names the attendance register itself,
            // even for school pupils (حاضری شاگردان مکتب
            // retrieved the exams structure at template
            // strength over the attendance phrase).
            // A travel agency mentioning its hotel/visa work
            // is transport, not the hotel its هوتل word
            // detects as (آژانس مسافرتی تکت هواپیما ویزه هوتل
            // retrieved hotel rooms over flight tickets).
            if (PhraseMatches(" " + normalized + " ",
                    AfghanIntent.Normalize("آژانس مسافرتی")) ||
                PhraseMatches(" " + normalized + " ",
                    AfghanIntent.Normalize("سفر اجنسي")) ||
                PhraseMatches(" " + normalized + " ",
                    "travel agency"))
                aliasKind = "transport";
            if (aliasKind == null &&
                PhraseMatches(" " + normalized + " ",
                    AfghanIntent.Normalize("حاضری")))
                aliasKind = "attendance_payroll";
            // Veterinary specialization replaces the human
            // clinic/hospital/pharmacy reading of the same
            // words: شفاخانه وترنری retrieved the hospital
            // (alias kind already set, so the old null-only
            // trigger never fired), کلینیک حیوانی the clinic,
            // animal/pet clinic and hospital likewise.
            if ((aliasKind == null || aliasKind == "hospital") &&
                (PhraseMatches(" " + normalized + " ",
                     AfghanIntent.Normalize("وترنری")) ||
                 PhraseMatches(" " + normalized + " ",
                     "veterinary") ||
                 PhraseMatches(" " + normalized + " ",
                     "animal clinic") ||
                 PhraseMatches(" " + normalized + " ",
                     "pet clinic") ||
                 PhraseMatches(" " + normalized + " ",
                     "animal hospital") ||
                 PhraseMatches(" " + normalized + " ",
                     "pet hospital") ||
                 (normalized.Split(' ').Any(w =>
                      w.StartsWith(
                          AfghanIntent.Normalize("حیوان"),
                          StringComparison.Ordinal)) &&
                  (PhraseMatches(" " + normalized + " ",
                       AfghanIntent.Normalize("کلینیک")) ||
                   PhraseMatches(" " + normalized + " ",
                       AfghanIntent.Normalize("شفاخانه")) ||
                   PhraseMatches(" " + normalized + " ",
                       AfghanIntent.Normalize("دواخانه")) ||
                   PhraseMatches(" " + normalized + " ",
                       AfghanIntent.Normalize("درملتون")) ||
                   PhraseMatches(" " + normalized + " ",
                       AfghanIntent.Normalize("داکتر"))))))
                aliasKind = "veterinary";
            // بیمارستان is the Iranian spelling users type for
            // شفاخانه; مریضان in the same request detects the
            // clinic template at full strength, so the hospital
            // phrase alone (بیمارستان مریضان بستری) retrieved
            // the clinic structure.
            if (aliasKind == null &&
                PhraseMatches(" " + normalized + " ",
                    AfghanIntent.Normalize("بیمارستان")))
                aliasKind = "hospital";
            // Same shape: آمبولانس مریض انتقال detects the
            // clinic template (مریض+انتقال joined contains
            // the مریضان alias) and shafakhana/rogtun patients
            // let the clinic patient phrase+token outscore
            // the hospital phrase. The hospital word itself
            // names the kind precisely.
            if (aliasKind == null &&
                (PhraseMatches(" " + normalized + " ",
                     AfghanIntent.Normalize("آمبولانس")) ||
                 PhraseMatches(" " + normalized + " ",
                     "shafakhana") ||
                 PhraseMatches(" " + normalized + " ",
                     "rogtun") ||
                 PhraseMatches(" " + normalized + " ",
                     "hospitel")))
                aliasKind = "hospital";
            // ریاست پاسپورت is the passport office register,
            // not the gov payroll its ریاست word detects as
            // (ریاست پاسپورت مراجعین retrieved attendance).
            if (aliasKind == null &&
                PhraseMatches(" " + normalized + " ",
                    AfghanIntent.Normalize("ریاست پاسپورت")))
                aliasKind = "government_registers";
            // An x-ray centre is the lab kind; the clinic
            // patient phrase+token outscored its phrase
            // (x-ray center patients retrieved clinic).
            if (aliasKind == null &&
                (PhraseMatches(" " + normalized + " ",
                     "x ray") ||
                 PhraseMatches(" " + normalized + " ",
                     "xray")))
                aliasKind = "lab";
            // Cycle-13 specializations, same shape as the
            // veterinary/hospital overrides above: the
            // precise phrase replaces the template/domain
            // reading of the same words. Online orders are
            // ecommerce, not the pharmacy/clothing/grocery
            // template their product word detects as; a
            // cooperative is savings, not the farming its
            // زراعتی word detects as; ریاست احصائیه and
            // د پاسپورټ ریاست are government registers, not
            // the gov payroll ریاست detects as; repairing
            // a sewing machine is maintenance, not the
            // tailoring خیاطی detects as; stitching school
            // uniforms is tailoring, not the school مکتب
            // detects as; shafa khana/shifakhana are the
            // hospital, like shafakhana.
            string paddedRequest = " " + normalized + " ";
            if (aliasKind == null &&
                PhraseMatches(paddedRequest, "online") &&
                (PhraseMatches(paddedRequest, "orders") ||
                 PhraseMatches(paddedRequest, "shop") ||
                 PhraseMatches(paddedRequest, "store") ||
                 PhraseMatches(paddedRequest, "pharmacy") ||
                 PhraseMatches(paddedRequest, "clothing") ||
                 PhraseMatches(paddedRequest, "grocery")))
                aliasKind = "ecommerce";
            if (aliasKind == null &&
                PhraseMatches(paddedRequest,
                    AfghanIntent.Normalize("کوپراتیف")))
                aliasKind = "savings";
            if (aliasKind == null &&
                PhraseMatches(paddedRequest,
                    AfghanIntent.Normalize("ریاست")) &&
                (PhraseMatches(paddedRequest,
                     AfghanIntent.Normalize("احصائیه")) ||
                 PhraseMatches(paddedRequest,
                     AfghanIntent.Normalize("پاسپورټ"))))
                aliasKind = "government_registers";
            if (aliasKind == null &&
                PhraseMatches(paddedRequest, "grocery") &&
                PhraseMatches(paddedRequest, "delivery"))
                aliasKind = "ecommerce";
            if (aliasKind == null &&
                PhraseMatches(paddedRequest,
                    AfghanIntent.Normalize(
                        "ترمیم ماشین خیاطی")))
                aliasKind = "maintenance";
            if (aliasKind == null &&
                PhraseMatches(paddedRequest,
                    AfghanIntent.Normalize("یونیفورم دوزی")))
                aliasKind = "tailoring";
            if (aliasKind == null &&
                (PhraseMatches(paddedRequest, "shafa khana") ||
                 PhraseMatches(paddedRequest, "shifakhana")))
                aliasKind = "hospital";

            var kinds = new HashSet<string>(
                CatalogueRecipes.Kinds, StringComparer.Ordinal);
            var catalogue = MergeSources(local, pack)
                .Where(r => kinds.Contains(r.Kind) &&
                            r.Entities.Count > 0)
                .ToList();
            if (catalogue.Count == 0) return null;
            var idf = CatalogueIdf(catalogue);
            string padded = " " + normalized + " ";
            string joined = normalized.Replace(" ", "");
            // Phrase bonus per kind, once per request: scoring
            // re-matched every phrase for every seed of a kind.
            var phraseBonusByKind = PhraseBonusByKind(
                padded, joined,
                new HashSet<string>(normalized.Split(' '),
                    StringComparer.Ordinal));
            // A weak generic/bare detection (دکان, فروشی,
            // خوراکه, طلا) beside a specific domain phrase
            // is the same request read less precisely: it
            // scored 30, inside the 0.6 precision band of a
            // 45-point phrase, so دکان میوه فروشی dragged
            // shop into top-k beside grocery and مرغداری
            // خوراکه مرغ dragged grocery beside poultry.
            // The phrase (44+) always outranks the weak
            // template (30) for top-1; dropping it only
            // cleans top-k. Alone, it still retrieves.
            if ((genericShop || weakBare) &&
                templateKind != null &&
                phraseBonusByKind.Keys.Any(
                    k => k != templateKind))
                templateKind = null;

            // ConfidenceOf parses dates and does Wilson math;
            // ranking called it per comparison. Cache by hash
            // for this call (recipes are fresh clones, so a
            // cross-call cache could go stale).
            var confidenceByHash =
                new Dictionary<string, double>(
                    StringComparer.Ordinal);
            Func<BuildRecipe, double> confidence = recipe =>
            {
                double cached;
                if (!confidenceByHash.TryGetValue(recipe.Hash,
                        out cached))
                {
                    cached = ConfidenceOf(recipe);
                    confidenceByHash[recipe.Hash] = cached;
                }
                return cached;
            };
            var bestByKind =
                new Dictionary<string, BuildRecipe>(
                    StringComparer.Ordinal);
            var scoreByKind =
                new Dictionary<string, double>(
                    StringComparer.Ordinal);
            foreach (var recipe in catalogue)
            {
                double score = CatalogueScore(recipe,
                    phraseBonusByKind, requestTokens, idf,
                    templateKind, fallbackKind, domainKind,
                    aliasKind, genericShop || weakBare);
                if (score < 14) continue;
                BuildRecipe existing;
                if (!bestByKind.TryGetValue(recipe.Kind,
                        out existing) ||
                    score > scoreByKind[recipe.Kind] ||
                    (score == scoreByKind[recipe.Kind] &&
                     (confidence(recipe) >
                          confidence(existing) ||
                      (confidence(recipe) ==
                           confidence(existing) &&
                       string.CompareOrdinal(recipe.Hash,
                           existing.Hash) < 0))))
                {
                    bestByKind[recipe.Kind] = recipe;
                    scoreByKind[recipe.Kind] = score;
                }
            }
            if (bestByKind.Count == 0) return null;
            double topScore = scoreByKind.Values.Max();
            // Precision filter: beside a strong domain hit,
            // phrase-only and generic-token kinds are noise in
            // the prompt, not alternatives.
            var ranked = bestByKind.Values
                .Where(r => scoreByKind[r.Kind] >=
                    Math.Max(14, topScore * 0.6))
                .OrderByDescending(r => scoreByKind[r.Kind])
                .ThenByDescending(r => confidence(r))
                .ThenBy(r => r.Kind, StringComparer.Ordinal)
                .Take(CatalogueTopK)
                .ToList();
            if (ranked.Count == 0) return null;
            const string header =
                "CATALOGUE (1,464-type Excel catalogue, " +
                "unverified structure hints): ";
            const string footer =
                ". Adapt the entity/field structure to the " +
                "user's words with Dari sheet names/labels; " +
                "user instructions and proven templates win, " +
                "never copy blindly.";
            int perRecipe = Math.Max(80,
                (MaxCatalogueHintChars - header.Length -
                 footer.Length) / ranked.Count);
            var parts = ranked.Select(r => BoundTo(
                r.Kind + ": " + ShapeSummary(r), perRecipe));
            return BoundTo(header +
                string.Join("; ", parts.ToArray()) + footer,
                MaxCatalogueHintChars);
        }

        // Non-database idioms whose domain noun alone
        // retrieved a confident structure (cycle-13 audit:
        // دعوت نامه عروسی بساز -> event, نرخ طلا امروز چند
        // است -> gold, سرم درد می کند دوا بخرم -> pharmacy,
        // فوتبال/کریکت بازی -> gym, خیاطی/کمپیوتر یاد می
        // گیرم and learning tailoring/computer -> their
        // kinds, my computer got a virus -> electronics).
        // A database-build word in the same request turns
        // the guard off: the user is building, not chatting.
        private static bool IsNonDatabaseIdiom(
            string normalized)
        {
            string padded = " " + normalized + " ";
            // بساز/build alone do not turn the guard off:
            // دعوت نامه عروسی بساز builds a Word invitation,
            // not a database.
            foreach (string build in new[]
                     {
                         "دیتابیس", "لیست", "ثبت",
                         "جدول", "database", "list",
                         "register", "track"
                     })
                if (PhraseMatches(padded,
                        AfghanIntent.Normalize(build)))
                    return false;
            foreach (string idiom in new[]
                     {
                         "یاد می گیرم", "یادمیگیرم",
                         "دعوت نامه عروسی", "کارت عروسی چاپ",
                         "wedding invitation",
                         "got a virus", "ویروس گرفت",
                         "play football with",
                         "played football",
                         "watched cricket",
                         "learning tailoring",
                         "learning computer",
                         "learning cooking",
                         "learning driving",
                         "learning english",
                         "نقاشی می کشم",
                         "درد می کند",
                         "دستور پخت"
                     })
                if (PhraseMatches(padded,
                        AfghanIntent.Normalize(idiom)))
                    return true;
            if (PhraseMatches(padded,
                    AfghanIntent.Normalize("نرخ")) &&
                PhraseMatches(padded,
                    AfghanIntent.Normalize("امروز")) &&
                PhraseMatches(padded,
                    AfghanIntent.Normalize("چند")))
                return true;
            if (PhraseMatches(padded,
                    AfghanIntent.Normalize("درد می کند")) &&
                PhraseMatches(padded,
                    AfghanIntent.Normalize("بخرم")))
                return true;
            if ((PhraseMatches(padded,
                     AfghanIntent.Normalize("فوتبال بازی")) ||
                 PhraseMatches(padded,
                     AfghanIntent.Normalize("کریکت بازی"))) &&
                (PhraseMatches(padded,
                     AfghanIntent.Normalize("می کنم")) ||
                 PhraseMatches(padded,
                     AfghanIntent.Normalize("دیدم"))))
                return true;
            return false;
        }

        // Phrases that name a field or an idiom, not a domain:
        // نمبر موبایل (phone number) detected mobile_shop over
        // the دکان/حاضری the request was about, and قدم به قدم
        // (step by step) detected gov payroll via bare قدم.
        // Stripped for detection only; tokens/phrases still see
        // the full request.
        private static string DetectText(string normalized)
        {
            string padded = " " + normalized + " ";
            foreach (string phrase in new[]
                     {
                         "نمبر موبایل", "شماره موبایل",
                         "نمبر مبایل", "شماره مبایل",
                         "phone number", "mobile number",
                         "قدم به قدم",
                         // Idioms, not domains: قدم زدن (a walk)
                         // detected gov payroll via bare قدم,
                         // دوا خوردم (I took medicine) the
                         // pharmacy via bare دوا.
                         "قدم زدن", "قدم می زنم",
                         "دوا خوردم", "دوا می خورم",
                         // می فروشی (you sell) is a verb, not
                         // the X فروشی shop suffix.
                         "می فروشی", "نمی فروشی"
                     })
                padded = padded.Replace(
                    " " + AfghanIntent.Normalize(phrase) + " ",
                    " ");
            return padded.Trim();
        }

        // Longest matching phrase wins the bonus: بودجه پروژه
        // (project budget) must outrank the bare بودجه
        // (budget) inside it, and هزینه شخصی the بودجه شخصی
        // neighbour. 40+length keeps every phrase above a
        // weak bare noun (30); the cap is 18 so a long
        // specific phrase (poultry processing) outranks
        // the bare neighbour noun (poultry) plus its kind
        // token, which the 14 cap let win.
        private static Dictionary<string, double>
            PhraseBonusByKind(string padded, string joined,
                HashSet<string> requestWords)
        {
            var bonus = new Dictionary<string, double>(
                StringComparer.Ordinal);
            foreach (var pair in CatalogueTermPhrasesNormalized)
            {
                int bestPhrase = 0;
                foreach (string phrase in pair.Value)
                    if (PhraseMatches(padded, phrase) ||
                        JoinedPhraseMatches(padded, joined, phrase))
                        bestPhrase = Math.Max(bestPhrase,
                            phrase.Replace(" ", "").Length);
                KeyValuePair<string, string>[] splits;
                if (CatalogueSplitPhrases.TryGetValue(
                        pair.Key, out splits))
                    foreach (var variant in splits)
                        if (requestWords.Contains(variant.Key) &&
                            PhraseMatches(padded, variant.Value))
                            bestPhrase = Math.Max(bestPhrase,
                                variant.Value.Replace(" ", "")
                                    .Length);
                if (bestPhrase > 0)
                    bonus[pair.Key] =
                        40 + Math.Min(18, bestPhrase);
            }
            // Misspelled constituent of a multi-word phrase
            // (wedding planer, property managment, diagnostic
            // centr, toy stor, perfume shp, تلویزون فروشی):
            // every other word matches exactly and the one
            // missing word is Damerau-1 from a request word
            // with the same first character. Below exact
            // strength, only when the kind has no exact
            // phrase. The exact words pin the domain, so
            // course in computer corse is safe here although
            // bare course stays excluded above. The fuzzy
            // candidate must not be an exact constituent
            // itself: shop in donut shop fuzzy-matched shoe
            // in shoe shop and dragged generic shop over
            // bakery, and کاری in نهال کاری باغ fuzzy-matched
            // کاشی in کاشی کاری over farming.
            foreach (var multi in CatalogueMultiPhrases)
            {
                // No exact-bonus skip: garmet factory clothes
                // already had the bare factory exact bonus
                // (47, tied with clothes) and the garment
                // factory fuzzy compound is the stronger
                // evidence. The fuzzy > existing check below
                // keeps an exact long phrase unbeaten.
                string missing = null;
                int exact = 0;
                bool allGenericExact = true;
                foreach (string word in multi.Value)
                {
                    if (requestWords.Contains(word) ||
                        requestWords.Contains(word + "s") ||
                        requestWords.Contains(word + "es"))
                    {
                        exact++;
                        if (!GenericExactWords.Contains(word))
                            allGenericExact = false;
                    }
                    else if (missing == null) missing = word;
                    else { missing = null; break; }
                }
                if (missing == null || exact == 0 ||
                    missing.Length < 3) continue;
                foreach (string word in requestWords)
                {
                    if (word.Length < 2 ||
                        multi.Value.Contains(word) ||
                        CataloguePhraseWords.Contains(word) ||
                        (allGenericExact &&
                         word.Length < 5) ||
                        word[0] != missing[0] ||
                        Math.Abs(word.Length -
                                 missing.Length) > 1 ||
                        !EditDistanceOne(word, missing))
                        continue;
                    int flat = 0;
                    foreach (string part in multi.Value)
                        flat += part.Length;
                    double fuzzy = 40 + Math.Min(14, flat);
                    double existing;
                    if (!bonus.TryGetValue(multi.Key,
                            out existing) || fuzzy > existing)
                        bonus[multi.Key] = fuzzy;
                    break;
                }
            }
            // Transliterated X-foroshi compounds (naqra
            // foroshi, simkart foroshi, gandum foroshi):
            // the noun map names the kind at phrase
            // strength for the noun+foroshi compound.
            if (requestWords.Contains("foroshi"))
                foreach (string word in requestWords)
                {
                    string kind;
                    if (!ForoshiNounKinds.TryGetValue(
                            word, out kind)) continue;
                    double strength = 40 + Math.Min(14,
                        word.Length + 7);
                    double existing;
                    if (!bonus.TryGetValue(kind,
                            out existing) ||
                        strength > existing)
                        bonus[kind] = strength;
                }
            // Misspellings: a request word at Damerau
            // distance 1 from a single-word phrase earns a
            // slightly weaker bonus for that kind, only when
            // the kind has no exact phrase (exact always
            // wins for that kind). First character must
            // match, so مسلمانی never reaches سلمانی.
            foreach (string word in requestWords)
            {
                if (word.Length < 5) continue;
                KeyValuePair<string, string>[] candidates;
                if (!CatalogueFuzzyPhrases.TryGetValue(
                        word[0], out candidates)) continue;
                foreach (var candidate in candidates)
                {
                    if (bonus.ContainsKey(candidate.Key) ||
                        Math.Abs(candidate.Value.Length -
                                 word.Length) > 1 ||
                        !EditDistanceOne(word, candidate.Value))
                        continue;
                    double fuzzy = 36 + Math.Min(10,
                        candidate.Value.Length);
                    double existing;
                    if (!bonus.TryGetValue(candidate.Key,
                            out existing) || fuzzy > existing)
                        bonus[candidate.Key] = fuzzy;
                }
            }
            // Glued English shop/store compounds with no
            // specific phrase (giftshop, toyshop, sweetshop)
            // are still shops, at weak generic strength.
            // Only when nothing specific matched at all, so
            // petshop/carpetshop never drag shop into top-k
            // beside their precise kind; workshop is its
            // own kind, never a generic shop.
            if (bonus.Count == 0)
                foreach (string word in requestWords)
                    if (word.Length >= 7 &&
                        word.All(c => c < 128) &&
                        word != "workshop" &&
                        word != "workshops" &&
                        (word.EndsWith("shop",
                             StringComparison.Ordinal) ||
                         word.EndsWith("store",
                             StringComparison.Ordinal) ||
                         word.EndsWith("shops",
                             StringComparison.Ordinal) ||
                         word.EndsWith("stores",
                             StringComparison.Ordinal)))
                    {
                        bonus["shop"] = 30;
                        break;
                    }
            return bonus;
        }

        private static double CatalogueScore(BuildRecipe recipe,
            Dictionary<string, double> phraseBonusByKind,
            HashSet<string> requestTokens,
            Dictionary<string, double> idf,
            string templateKind, string fallbackKind,
            string domainKind, string aliasKind, bool weakTemplate)
        {
            double score = 0;
            if (aliasKind != null)
            {
                // The alias names this kind precisely; the
                // template/domain it was detected through is
                // the less precise reading of the same word.
                if (recipe.Kind == aliasKind) score = 110;
            }
            else if (recipe.Kind == templateKind)
                score = weakTemplate ? 30 : 100;
            else if (recipe.Kind == domainKind) score = 95;
            else if (recipe.Kind == fallbackKind) score = 55;
            double phraseBonus;
            if (phraseBonusByKind.TryGetValue(recipe.Kind,
                    out phraseBonus))
                score += phraseBonus;
            // IDF-weighted token overlap, capped so token mass
            // cannot outrank a Dari domain match: rare tokens
            // (karat, nozzle, hive) outweigh generic ones
            // (sales, total, customer) by their catalogue
            // document frequency.
            double tokenScore = 0;
            var seen = new HashSet<string>(
                StringComparer.Ordinal);
            foreach (string token in recipe.Kind.Split('_'))
                tokenScore += TokenWeight(token, 3.0, seen, "k:",
                    requestTokens, idf);
            foreach (var entity in recipe.Entities)
            {
                foreach (string token in entity.Key.Split('_'))
                    tokenScore += TokenWeight(token, 2.0, seen,
                        "e:", requestTokens, idf);
                foreach (var field in entity.Fields)
                    foreach (string token in field.Key.Split('_'))
                        tokenScore += TokenWeight(token, 1.0,
                            seen, "f:", requestTokens, idf);
            }
            return score + Math.Min(35, tokenScore);
        }

        private static double TokenWeight(string rawToken,
            double baseWeight, HashSet<string> seen, string role,
            HashSet<string> requestTokens,
            Dictionary<string, double> idf)
        {
            string token = StemToken(rawToken);
            if (token.Length < 3 ||
                CatalogueStopTokens.Contains(token) ||
                !seen.Add(role + token) ||
                !requestTokens.Contains(token))
                return 0;
            double weight;
            return baseWeight *
                (idf.TryGetValue(token, out weight) ? weight : 1.0);
        }

        // Document frequency over catalogue kinds (a token in
        // half the kinds says almost nothing about the domain),
        // as log(1 + kinds / (1 + df)).
        private static Dictionary<string, double> CatalogueIdf(
            List<BuildRecipe> catalogue)
        {
            var tokensByKind =
                new Dictionary<string, HashSet<string>>(
                    StringComparer.Ordinal);
            foreach (var recipe in catalogue)
            {
                HashSet<string> tokens;
                if (!tokensByKind.TryGetValue(recipe.Kind,
                        out tokens))
                    tokensByKind[recipe.Kind] = tokens =
                        new HashSet<string>(StringComparer.Ordinal);
                foreach (string token in recipe.Kind.Split('_'))
                    AddIdfToken(tokens, token);
                foreach (var entity in recipe.Entities)
                {
                    foreach (string token in entity.Key.Split('_'))
                        AddIdfToken(tokens, token);
                    foreach (var field in entity.Fields)
                        foreach (string token in
                                 field.Key.Split('_'))
                            AddIdfToken(tokens, token);
                }
            }
            var df = new Dictionary<string, int>(
                StringComparer.Ordinal);
            foreach (var tokens in tokensByKind.Values)
                foreach (string token in tokens)
                {
                    int count;
                    df[token] = df.TryGetValue(token, out count)
                        ? count + 1 : 1;
                }
            var idf = new Dictionary<string, double>(
                StringComparer.Ordinal);
            foreach (var pair in df)
                idf[pair.Key] = Math.Log(
                    1.0 + tokensByKind.Count / (1.0 + pair.Value));
            return idf;
        }

        private static void AddIdfToken(
            HashSet<string> tokens, string rawToken)
        {
            string token = StemToken(rawToken);
            if (token.Length >= 3 &&
                !CatalogueStopTokens.Contains(token))
                tokens.Add(token);
        }

        // Stemmed request tokens plus Dari/English synonym
        // expansion into catalogue structure tokens.
        private static HashSet<string> ExpandRequestTokens(
            string normalized)
        {
            var tokens = new HashSet<string>(
                StringComparer.Ordinal);
            foreach (string raw in normalized.Split(' '))
            {
                if (raw.Length == 0) continue;
                tokens.Add(StemToken(raw));
                foreach (string form in ExpansionForms(raw))
                {
                    string[] expanded;
                    if (CatalogueTokenExpansion.TryGetValue(
                            form, out expanded))
                        foreach (string token in expanded)
                            tokens.Add(StemToken(token));
                }
            }
            return tokens;
        }

        // The token plus Dari plural/possessive-stripped forms
        // (کندوهای -> کندو, کارمندان -> کارمند, دکانم -> دکان).
        private static IEnumerable<string> ExpansionForms(
            string token)
        {
            yield return token;
            foreach (string suffix in
                     new[] { "های", "ها", "ان", "م" })
                if (token.Length > suffix.Length + 2 &&
                    token.EndsWith(suffix,
                        StringComparison.Ordinal))
                    yield return token.Substring(
                        0, token.Length - suffix.Length);
        }

        // Light English stemming, applied to request and
        // catalogue tokens alike: hives/occupations/employees/
        // salaries/fees reach hive/occupation/employee/salary/
        // fee. status/business keep their final s.
        private static string StemToken(string token)
        {
            if (token == null || token.Length < 4 ||
                token.Any(c => c >= 128))
                return token ?? "";
            if (token.EndsWith("ies", StringComparison.Ordinal) &&
                token.Length > 4)
                return token.Substring(0, token.Length - 3) + "y";
            if (token.EndsWith("sses", StringComparison.Ordinal) ||
                token.EndsWith("shes", StringComparison.Ordinal) ||
                token.EndsWith("ches", StringComparison.Ordinal) ||
                token.EndsWith("xes", StringComparison.Ordinal) ||
                token.EndsWith("zes", StringComparison.Ordinal))
                return token.Substring(0, token.Length - 2);
            if (token.EndsWith("s", StringComparison.Ordinal) &&
                !token.EndsWith("ss", StringComparison.Ordinal) &&
                !token.EndsWith("us", StringComparison.Ordinal) &&
                !token.EndsWith("is", StringComparison.Ordinal))
                return token.Substring(0, token.Length - 1);
            return token;
        }

        // Whole-word phrase match with Dari/English plural
        // suffixes (زنبورها, امتحانات, hives), never a glued
        // substring (بانکی, کرایه موتر for rent). Pashto
        // oblique forms match too (cycle-13 audit: د غنمو
        // پلورنځی, د هګیو دوکان, د بورې او مالګې دوکان,
        // د تذکرې وېش, د مالیې دفتر, د قرضو صندوق retrieved
        // the generic shop or nothing): oblique plural
        // ونو/و suffixes (غنمو, ګنډلو, ټایرونو) and final
        // ه -> ې/و (بورې, اوړو), ۍ -> یو (هګیو), ې -> و
        // (شیدو) and Pashto-letter ی -> یو (غوړیو) variants
        // of the phrase's last word.
        private static bool PhraseMatches(
            string padded, string phrase)
        {
            if (phrase.Length == 0) return false;
            string hay = padded;
            foreach (string suffix in
                     new[] { "", "ها", "های", "ات", "ان",
                             "ونو", "و", "s", "es" })
                if (hay.Contains(" " + phrase + suffix + " "))
                    return true;
            char last = phrase[phrase.Length - 1];
            string stem = phrase.Substring(
                0, phrase.Length - 1);
            if (last == 'ه')
                return hay.Contains(" " + stem + "ې ") ||
                       hay.Contains(" " + stem + "و ");
            if (last == 'ۍ')
                return hay.Contains(" " + stem + "یو ");
            if (last == 'ې')
                return hay.Contains(" " + stem + "و ");
            if (last == 'ی' && phrase.Any(c =>
                    "ړږښڅځټډڼګ".IndexOf(c) >= 0))
                return hay.Contains(" " + stem + "یو ");
            return false;
        }

        // Glued-compound forms. Dari users type
        // کفشفروشی/میوهفروشی/قالینبافی as one word, and the
        // whole-word match above retrieved nothing (or the
        // bare قالین shop neighbour over قالین بافی weaving):
        // a multi-word Dari phrase matches its space-free
        // form anywhere in the space-free request (suffixes
        // glue on too: کفشفروشیها). English glued compounds
        // (goldshop, mobileshop, projectbudget) must be the
        // whole token: joined-substring matching read
        // "pet shop" inside "carpetshop" and retrieved
        // veterinary for a carpet shop. A single Dari word
        // glued to فروشی/فروش (خشکبارفروشی, لبنیاتفروشی,
        // سولرفروشی, سیمکارتفروشی) names the selling
        // business; a bare single word glued inside another
        // (بانک in بانکی) still never matches.
        private static bool JoinedPhraseMatches(
            string padded, string joined, string phrase)
        {
            if (phrase.IndexOf(' ') < 0)
                return phrase.Length >= 4 &&
                       phrase.Any(c => c >= 128) &&
                       joined.Contains(phrase + "فروش");
            string flat = phrase.Replace(" ", "");
            if (flat.Length < 6) return false;
            if (flat.All(c => c < 128))
                return padded.Contains(" " + flat + " ") ||
                       padded.Contains(" " + flat + "s ") ||
                       padded.Contains(" " + flat + "es ");
            // خانه-initial phrases (خانه فروشی/کرایه/گروی)
            // must start a token glued: آشپزخانهفروشی and
            // کتابخانهفروشی contain خانهفروشی only because
            // خانه ends the compound, and dragged rent into
            // a kitchenware shop's top-k.
            if (phrase.StartsWith(
                    AfghanIntent.Normalize("خانه "),
                    StringComparison.Ordinal))
                return padded.Split(' ').Any(token =>
                    token.StartsWith(flat,
                        StringComparison.Ordinal));
            return joined.Contains(flat);
        }
        private static string BoundTo(string text, int max)
        {
            text = text ?? "";
            if (text.Length <= max) return text;
            int cut = Math.Max(1, max - 1);
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut).TrimEnd() + "…";
        }

        private static string Default(KnowledgePack pack, string template, string key)
        {
            string value;
            if (template.Length > 0 &&
                pack.TemplateDefaults.TryGetValue(template + "." + key, out value))
                return value;
            return pack.TemplateDefaults.TryGetValue("default." + key, out value)
                ? value : null;
        }

        private static RecipeAdvice Describe(BuildRecipe recipe, double score, bool exact)
        {
            bool proven = IsProven(recipe);
            bool repeatedFailure = exact && recipe.SuccessCount == 0 &&
                                   recipe.FailureCount >= 2;
            string text;
            string textFa;
            if (repeatedFailure)
            {
                text = "LEARNING WARNING: this exact structure failed verification " +
                       recipe.FailureCount + " time(s) and never succeeded (" +
                       ShapeSummary(recipe) + "). Review the preview carefully; " +
                       "a proven template or a simpler composition may work better.";
                textFa = "هشدار یادگیری: همین ساختار " + recipe.FailureCount +
                         " بار در بررسی ناموفق بوده و هرگز موفق نشده است. " +
                         "پیش‌نمایش را با دقت بررسی کنید؛ قالب اثبات‌شده یا " +
                         "ساختار ساده‌تر شاید بهتر باشد.";
            }
            else if (exact && proven)
            {
                text = "LEARNING: this exact structure verified " +
                       recipe.SuccessCount + " time(s) in OMNIX memory (" +
                       ShapeSummary(recipe) + ").";
                textFa = "یادگیری: همین ساختار در حافظهٔ OMNIX " +
                         recipe.SuccessCount + " بار بررسی و تأیید شده است.";
            }
            else if (exact)
            {
                text = "LEARNING: this exact structure is in OMNIX memory " +
                       "(verified " + recipe.SuccessCount + ", failed " +
                       recipe.FailureCount + "; " + ShapeSummary(recipe) + ").";
                textFa = "یادگیری: همین ساختار در حافظهٔ OMNIX هست (موفق " +
                         recipe.SuccessCount + "، ناموفق " +
                         recipe.FailureCount + ").";
            }
            else
            {
                text = "LEARNING: a similar proven structure verified " +
                       recipe.SuccessCount + " time(s) (" + ShapeSummary(recipe) +
                       (recipe.Template.Length > 0
                           ? ", template " + recipe.Template : "") + ").";
                textFa = "یادگیری: ساختار مشابه اثبات‌شده‌ای " +
                         recipe.SuccessCount + " بار بررسی و تأیید شده است" +
                         (recipe.Template.Length > 0
                             ? " (قالب «" + recipe.Template + "»)" : "") + ".";
            }
            return new RecipeAdvice
            {
                Text = Bound(text),
                TextFa = Bound(textFa),
                RecipeHash = recipe.Hash,
                // Never suggest the template of an unproven/repeatedly
                // failing shape: the warning text and the suggestion
                // must not contradict each other.
                SuggestedTemplate = proven && recipe.Template.Length > 0
                    ? recipe.Template : null,
                ExactShape = exact,
                Proven = proven,
                RepeatedFailure = repeatedFailure,
                Score = score,
                Confidence = ConfidenceOf(recipe)
            };
        }

        private static string ShapeSummary(BuildRecipe recipe)
        {
            var parts = recipe.Entities.Take(6).Select(e =>
                e.Key + "(" + string.Join(",",
                    e.Fields.Take(6).Select(f => f.Key + ":" + f.Type).ToArray()) +
                (e.Fields.Count > 6 ? ",…" : "") + ")");
            return string.Join(" + ", parts.ToArray());
        }

        /// <summary>Jaccard over entity keys, entity.field:type and trait tokens.</summary>
        internal static double Similarity(BuildRecipe a, BuildRecipe b)
        {
            return Similarity(Tokens(a), Tokens(b));
        }

        private static double Similarity(HashSet<string> left,
            HashSet<string> right)
        {
            if (left.Count == 0 || right.Count == 0) return 0;
            int both = left.Count(right.Contains);
            int union = left.Count + right.Count - both;
            return union == 0 ? 0 : (double)both / union;
        }

        private static HashSet<string> Tokens(BuildRecipe recipe)
        {
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entity in recipe.Entities)
            {
                tokens.Add("e:" + entity.Key);
                foreach (var field in entity.Fields)
                {
                    tokens.Add("f:" + entity.Key + "." + field.Key + ":" + field.Type);
                    if (!string.IsNullOrEmpty(field.Traits))
                        foreach (string trait in field.Traits.Split(','))
                            tokens.Add("t:" + entity.Key + "." + field.Key + ":" + trait);
                }
            }
            return tokens;
        }

        private static string Bound(string text)
        {
            text = text ?? "";
            if (text.Length <= MaxAdviceChars) return text;
            int cut = MaxAdviceChars - 1;
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut).TrimEnd() + "…";
        }
    }
}
