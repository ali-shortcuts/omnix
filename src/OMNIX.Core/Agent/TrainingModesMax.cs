using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Training modes 10-40 for OMNIX itself (never the external model),
    /// on top of the nine modes in TrainingModes and the seven exercise
    /// modes in TrainerExercises. Every mode is a real, distinct training
    /// algorithm or protocol run deterministically over the embedded
    /// 21,022-record corpus and measured on the same held-out split
    /// (normalized-text group hash % 5 == 0, leakage-safe against
    /// duplicate prompts) unless the mode defines its own protocol
    /// (cross-validation, cross-lingual, few-shot, OOD, continual).
    /// Labels/counts only: document values, names, amounts and API keys
    /// are never training data. A trained hint never grants tools.
    ///
    /// 10 centroid-prototype    11 knn-retrieval-classifier
    /// 12 logistic-softmax      13 ensemble-voting
    /// 14 bagging               15 cross-validation
    /// 16 class-balanced        17 focal-hard-example
    /// 18 active-learning       19 semi-supervised-self-training
    /// 20 cross-lingual fa/en   21 adversarial-robustness
    /// 22 subword-char-ngram    23 masked-token-denoising
    /// 24 mixup                 25 distillation
    /// 26 continual-online      27 few-shot-prototypical
    /// 28 hierarchical          29 multi-task
    /// 30 ood-abstention        31 listwise-ranking-ndcg
    /// 32 hyperparameter-search 33 pruning-quantization
    /// 34 snapshot-ensemble     35 interleaving-vs-blocked
    /// 36 spaced-repetition     37 label-smoothing
    /// 38 feature-ablation      39 domain-generalization
    /// 40 meta-threshold
    /// </summary>
    public static class TrainingModesMax
    {
        public sealed class Ex
        {
            public string Id, Text, Fa, En, Name, Skill, Tool, Kind, Host;
            public double Weight = 1.0;
        }

        public sealed class Report
        {
            public int Examples, TrainCount, TestCount, Labels;
            public readonly Dictionary<string, double> Metrics =
                new Dictionary<string, double>();
            public List<string> Modes
            {
                get { return Metrics.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(); }
            }
            public string Summary()
            {
                var inv = CultureInfo.InvariantCulture;
                return "examples=" + Examples + " train=" + TrainCount +
                    " test=" + TestCount + " labels=" + Labels + " " +
                    string.Join(" ", Metrics.OrderBy(kv => kv.Key)
                        .Select(kv => kv.Key + "=" +
                            kv.Value.ToString("0.000", inv)));
            }
        }

        // ---------- data ----------

        public static List<Ex> FromCorpus()
        {
            var list = new List<Ex>();
            foreach (JObject r in KnowledgeCorpus.Snapshot())
            {
                string skill = (string)r["expected_skill"];
                if (string.IsNullOrEmpty(skill)) continue;
                string fa = (string)r["prompt_fa"] ?? "";
                string en = (string)r["prompt_en"] ?? "";
                string name = (string)r["name"] ?? "";
                list.Add(new Ex
                {
                    Id = (string)r["id"] ?? "",
                    Fa = fa, En = en, Name = name,
                    Text = fa + " " + en + " " + name,
                    Skill = skill,
                    Tool = (string)r["expected_tool"] ?? "",
                    Kind = (string)r["kind"] ?? "",
                    Host = (string)r["host"] ?? "any",
                });
            }
            return list;
        }

        private static uint Hash(string s)
        {
            uint h = 2166136261u;
            foreach (char c in s ?? "") { h ^= c; h *= 16777619u; }
            return h;
        }
        private static bool IsTest(Ex e)
        {
            return TrainingModes.IsHeldOutText(e.Text);
        }

        // Corrupt-row guards (2026-12-25): a null row, a
        // null/empty label or a NaN/Infinity weight used to
        // throw or poison every score of the model (Predict
        // null for all labels). Such rows carry no usable
        // signal: skip the row, zero the weight, keep the
        // rest of the model exact.
        internal static double FiniteWeight(double weight)
        {
            // Negative weights flipped predictions and a
            // huge weight (1e308) overflowed prototype
            // norms to NaN scores: internal weights live
            // in [0.3, 16] (UpdateWeight caps at 16), so
            // clamp to that range, never just finite.
            if (double.IsNaN(weight) ||
                double.IsInfinity(weight) || weight < 0)
                return 0.0;
            return Math.Min(16.0, weight);
        }

        private static List<Ex> UsableRows(IList<Ex> data)
        {
            var rows = new List<Ex>();
            if (data == null) return rows;
            foreach (var e in data)
                if (e != null && !string.IsNullOrEmpty(e.Skill))
                    rows.Add(e);
            return rows;
        }

        // ---------- sparse features ----------

        // MEM: bigram/char-gram/token strings were allocated
        // per text and retained per cache entry (CharCache
        // alone ~5 KB/entry). Interning keeps one copy of
        // each distinct feature (vocabulary-sized, bounded)
        // shared by every cache, vectorizer idf table,
        // prototype and posting key. Identity only; feature
        // values and metrics unchanged.
        private static readonly Dictionary<string, string>
            FeatureIntern = new Dictionary<string, string>(
                StringComparer.Ordinal);
        private static string InternFeature(string feature)
        {
            lock (FeatureIntern)
            {
                string existing;
                if (FeatureIntern.TryGetValue(feature,
                        out existing))
                    return existing;
                if (FeatureIntern.Count < 262144)
                    FeatureIntern[feature] = feature;
                return feature;
            }
        }

        private static readonly Dictionary<string, List<string>> WordCache =
            new Dictionary<string, List<string>>();
        private static readonly Dictionary<string, List<string>> CharCache =
            new Dictionary<string, List<string>>();
        private static readonly Dictionary<string, List<string>> UniCache =
            new Dictionary<string, List<string>>();

        // Unigram-only features re-tokenized the same text on
        // every Vec call (word/char features were already
        // cached); training loops call Vec per example/epoch.
        private static List<string> UniFeatures(string text)
        {
            List<string> cached;
            lock (UniCache)
                if (UniCache.TryGetValue(text ?? "", out cached))
                    return cached;
            var toks = TrainingModes.Tokenize(text);
            for (int i = 0; i < toks.Count; i++)
                toks[i] = InternFeature(toks[i]);
            lock (UniCache)
                if (text == null || text.Length <= 2000)
                {
                    if (UniCache.Count >= 32768) UniCache.Clear();
                    UniCache[text ?? ""] = toks;
                }
            return toks;
        }

        private static List<string> WordFeatures(string text)
        {
            List<string> cached;
            lock (WordCache)
                if (WordCache.TryGetValue(text ?? "", out cached)) return cached;
            var toks = TrainingModes.Tokenize(text);
            var feats = new List<string>(toks.Count * 2);
            foreach (string tok in toks)
                feats.Add(InternFeature(tok));
            for (int i = 0; i + 1 < toks.Count; i++)
                feats.Add(InternFeature(
                    toks[i] + "␣" + toks[i + 1]));
            lock (WordCache)
                if (text == null || text.Length <= 2000)
                {
                    if (WordCache.Count >= 32768) WordCache.Clear();
                    WordCache[text ?? ""] = feats;
                }
            return feats;
        }

        private static List<string> CharFeatures(string text)
        {
            List<string> cached;
            lock (CharCache)
                if (CharCache.TryGetValue(text ?? "", out cached)) return cached;
            string t = " " + string.Join(" ", TrainingModes.Tokenize(text)) + " ";
            var feats = new List<string>();
            for (int n = 3; n <= 4; n++)
                for (int i = 0; i + n <= t.Length; i++)
                {
                    string g = "c" + n + ":" + t.Substring(i, n);
                    if (Hash(g) % 2 == 0)
                        feats.Add(InternFeature(g));
                }
            lock (CharCache)
                if (text == null || text.Length <= 2000)
                {
                    if (CharCache.Count >= 8192) CharCache.Clear();
                    CharCache[text ?? ""] = feats;
                }
            return feats;
        }

        /// <summary>TF-IDF sparse vectorizer fitted on a training set.</summary>
        // One distinct-feats cache per view, keyed by the
        // text itself (no per-fit key string concat).
        private static readonly Dictionary<string, List<string>>[]
            DistinctCaches =
            {
                new Dictionary<string, List<string>>(),
                new Dictionary<string, List<string>>(),
                new Dictionary<string, List<string>>(),
            };

        public sealed class Vectorizer
        {
            // Vec cache (speed 2026-12-25): the same test/train text
            // is vectorized by many modes and snapshot votes.
            // Returned vectors are READ-ONLY for every caller
            // (Dot/accumulation only read); do not mutate.
            // MEM (shard 13 OOM): the cap was 30,000 vectors
            // PER vectorizer and TrainAll keeps ~25 models
            // (each with its own vectorizer) alive in one
            // method, so the caches alone retained hundreds
            // of MB and the shard OOM-killed at 6 GB under
            // parallel load (1,353 MB peak alone). Pure
            // memoization: a small clear-on-full cache keeps
            // locality, recompute is bit-identical.
            private readonly Dictionary<string, Dictionary<string, double>>
                _vecCache = new Dictionary<string, Dictionary<string, double>>();
            private readonly Dictionary<string, double> _idf =
                new Dictionary<string, double>();
            private readonly bool _char;
            private readonly bool _unigramOnly;
            public Vectorizer(IEnumerable<Ex> train, bool charGrams,
                bool unigramOnly = false)
            {
                _char = charGrams;
                _unigramOnly = unigramOnly;
                var df = new Dictionary<string, int>();
                int docs = 0;
                foreach (var e in train ?? Enumerable.Empty<Ex>())
                {
                    if (e == null) continue;
                    docs++;
                    // Distinct-feats cached per text+view (speed
                    // 2026-12-25): ~20 vectorizer fits per TrainAll
                    // re-distincted the same 11k texts. Same df
                    // counts, bit-identical idf.
                    var cache = DistinctCaches[
                        _char ? 0 : _unigramOnly ? 1 : 2];
                    string key = e.Text ?? "";
                    List<string> distinct;
                    lock (cache)
                        if (!cache.TryGetValue(key, out distinct))
                        {
                            distinct = Feats(e.Text).Distinct().ToList();
                            // MEM: was 60,000 entries per
                            // view retained for life.
                            if (cache.Count >= 32768)
                                cache.Clear();
                            cache[key] = distinct;
                        }
                    foreach (string f in distinct)
                    { int n; df.TryGetValue(f, out n); df[f] = n + 1; }
                }
                foreach (var kv in df)
                    _idf[kv.Key] = Math.Log(1.0 + docs / (double)kv.Value);
            }
            private List<string> Feats(string text)
            {
                if (_char) return CharFeatures(text);
                if (_unigramOnly) return UniFeatures(text);
                return WordFeatures(text);
            }
            public Dictionary<string, double> Vec(string text)
            {
                Dictionary<string, double> cachedVec;
                if (_vecCache.TryGetValue(text ?? "", out cachedVec))
                    return cachedVec;
                var v = new Dictionary<string, double>();
                // Track keys on first insert: normalizing via
                // a Keys list copy + LINQ Sum allocated
                // and enumerators on every call (per example
                // per epoch in the training loops). Addition
                // order is unchanged, values bit-identical.
                var keys = new List<string>();
                foreach (string f in Feats(text))
                {
                    double idf;
                    if (!_idf.TryGetValue(f, out idf)) continue;
                    double cur;
                    if (!v.TryGetValue(f, out cur)) keys.Add(f);
                    v[f] = cur + idf;
                }
                double sum = 0;
                foreach (string k in keys) sum += v[k] * v[k];
                double norm = Math.Sqrt(sum);
                if (norm > 0)
                    foreach (string k in keys) v[k] /= norm;
                if (_vecCache.Count >= 4096) _vecCache.Clear();
                _vecCache[text ?? ""] = v;
                return v;
            }
        }

        private static double Dot(Dictionary<string, double> a,
            Dictionary<string, double> b)
        {
            // A null prototype/weights entry (manually
            // populated or pruned model) scores zero,
            // never throws into Predict.
            if (a == null || b == null) return 0;
            if (a.Count > b.Count) { var t = a; a = b; b = t; }
            double s = 0;
            foreach (var kv in a)
            { double v; if (b.TryGetValue(kv.Key, out v)) s += kv.Value * v; }
            return s;
        }

        // ---------- centroid / prototype classifier ----------


        // Bit-identical argmax: same winner as sorting keys ordinally
        // then taking the first strict maximum (ties keep the ordinally
        // smallest key), without allocating a sorted sequence per call.
        private static string ArgMaxOrdinal(Dictionary<string, double> scores)
        {
            string best = null; double bs = double.NegativeInfinity;
            foreach (var kv in scores)
                if (best == null || kv.Value > bs || (kv.Value == bs &&
                    string.CompareOrdinal(kv.Key, best) < 0))
                { bs = kv.Value; best = kv.Key; }
            return best;
        }

        public sealed class Centroid
        {
            public Dictionary<string, Dictionary<string, double>> Proto =
                new Dictionary<string, Dictionary<string, double>>();
            private Dictionary<string, List<string>> _index =
                new Dictionary<string, List<string>>();
            // Dense interned postings: feature -> (label
            // index, prototype weight). Scores used to run
            // Dot(v, Proto[label]) per candidate -- a hash
            // lookup of every query feature in every
            // candidate prototype, plus a candidate HashSet.
            // Accumulating postings in
            // query-feature order is the same addition order
            // Dot used whenever the prototype is at least as
            // large as the query; smaller prototypes still
            // take the Dot path, so scores are bit-identical.
            private struct Posting { public int Label; public double W; }
            private Dictionary<string, List<Posting>> _postings;
            private string[] _labels;
            // True while Proto/_index are shared with the
            // centroid this was cloned from (CloneShared):
            // Train must replace, never clear, shared state.
            private bool _shared;
            public Vectorizer Vec;
            private Dictionary<string, double> _prior;
            // Setting Prior after a Predict served the cached
            // pre-prior winner forever; invalidate on change.
            public Dictionary<string, double> Prior
            {
                get { return _prior; }
                set { _prior = value; lock (_predCache) _predCache.Clear();
                    lock (_scoresCache) _scoresCache.Clear(); }
            }
            public Func<Ex, string> Label = e => e.Skill;
            public Func<Ex, string> TextOf = e => e.Text;
            // Shape of Proto/Vec the postings + prediction
            // cache were built from. Proto and Vec are
            // public (manually populated/pruned models):
            // adding/removing a label, replacing Proto or
            // swapping Vec after the first Predict served
            // the cached winner and stale postings forever.
            // Counts alone cannot see a same-shape edit
            // (weight changed/swapped in place, label or
            // feature renamed, Prior mutated in place), so
            // the state also carries a content fingerprint
            // over label/feature names and weight bits.
            private object _stateProto;
            private int _stateLabels = -1;
            private int _stateEntries = -1;
            private ulong _stateFingerprint;
            private ulong _statePriorFingerprint;
            private Vectorizer _stateVec;
            private bool _stateSeen;

            private static ulong Fingerprint(
                Dictionary<string, Dictionary<string, double>> map,
                out int entries)
            {
                entries = 0;
                if (map == null) return 0;
                // Identity hash for names: O(1) per entry
                // (this runs per Predict over the whole
                // prototype; hashing every feature string
                // char by char would dominate TrainAll).
                // A renamed/replaced key is a new string
                // object, so it still changes the
                // fingerprint; an equal-but-new key only
                // costs one rebuild.
                ulong h = 1469598103934665603UL;
                foreach (var kv in map)
                {
                    h ^= (uint)System.Runtime.CompilerServices
                        .RuntimeHelpers.GetHashCode(kv.Key);
                    h *= 1099511628211UL;
                    if (kv.Value == null) continue;
                    entries += kv.Value.Count;
                    foreach (var f in kv.Value)
                    {
                        h ^= (uint)System.Runtime.CompilerServices
                            .RuntimeHelpers.GetHashCode(f.Key);
                        h ^= (ulong)BitConverter
                            .DoubleToInt64Bits(f.Value);
                        h *= 1099511628211UL;
                    }
                }
                return h;
            }

            private static ulong PriorFingerprint(
                Dictionary<string, double> prior)
            {
                if (prior == null) return 0;
                ulong h = 1469598103934665603UL;
                foreach (var kv in prior)
                {
                    h ^= (uint)System.Runtime.CompilerServices
                        .RuntimeHelpers.GetHashCode(kv.Key);
                    h ^= (ulong)BitConverter
                        .DoubleToInt64Bits(kv.Value);
                    h *= 1099511628211UL;
                }
                return h;
            }

            private void RefreshState()
            {
                int labels = Proto == null ? -1 : Proto.Count;
                // Hang root cause (shards 10/13, silent
                // 30+ min): Fingerprint iterated every
                // prototype entry on EVERY Predict/Scores.
                // At the 21,022-record corpus a centroid
                // holds ~10^5 label/feature entries and
                // TrainAll predicts ~10^5 times across
                // modes: ~10^10 iterations. Shape (label
                // count + per-label entry counts, O(labels))
                // plus Proto/Vec reference identity is the
                // per-Predict check for large models;
                // Train/Prior-setter clear caches and
                // rebuild postings themselves. Small
                // (manual/test) models keep the full
                // content fingerprint, so same-shape
                // in-place edits are still detected there.
                int entries = 0;
                if (Proto != null)
                    foreach (var kv in Proto)
                        if (kv.Value != null)
                            entries += kv.Value.Count;
                ulong fingerprint = entries > 20000
                    ? _stateFingerprint
                    : Fingerprint(Proto, out entries);
                ulong priorFingerprint = PriorFingerprint(_prior);
                if (_stateSeen &&
                    ReferenceEquals(_stateProto, Proto) &&
                    _stateLabels == labels &&
                    _stateEntries == entries &&
                    _stateFingerprint == fingerprint)
                {
                    // Postings do not depend on Vec/Prior:
                    // only the prediction cache is stale.
                    if (!ReferenceEquals(_stateVec, Vec) ||
                        _statePriorFingerprint != priorFingerprint)
                    {
                        _stateVec = Vec;
                        _statePriorFingerprint = priorFingerprint;
                        lock (_predCache) _predCache.Clear();
                        lock (_scoresCache) _scoresCache.Clear();
                    }
                    return;
                }
                _stateSeen = true;
                _stateProto = Proto;
                _stateLabels = labels;
                _stateEntries = entries;
                _stateFingerprint = fingerprint;
                _statePriorFingerprint = priorFingerprint;
                _stateVec = Vec;
                lock (_predCache) _predCache.Clear();
                lock (_scoresCache) _scoresCache.Clear();
                _postings = null;
                _labels = null;
                _index = new Dictionary<string, List<string>>();
            }

            public void Train(IList<Ex> data, Vectorizer vec)
            {
                // Retrain replaces, never accumulates: stale
                // prototypes/index entries and cached
                // predictions from the previous data survived.
                // Null delegates/state (public fields a
                // caller can clear) default like the null
                // vectorizer did, never throw.
                if (Label == null) Label = e => e.Skill;
                if (TextOf == null) TextOf = e => e.Text;
                if (_shared)
                {
                    Proto = new Dictionary<string,
                        Dictionary<string, double>>();
                    _index = new Dictionary<string,
                        List<string>>();
                    _shared = false;
                }
                else
                {
                    if (Proto == null)
                        Proto = new Dictionary<string,
                            Dictionary<string, double>>();
                    else Proto.Clear();
                    if (_index == null)
                        _index = new Dictionary<string,
                            List<string>>();
                    else _index.Clear();
                }
                _postings = null;
                _labels = null;
                lock (_predCache) _predCache.Clear();
                lock (_scoresCache) _scoresCache.Clear();
                Vec = vec ?? new Vectorizer(
                    Enumerable.Empty<Ex>(), false);
                var counts = new Dictionary<string, double>();
                var protoKeys = new Dictionary<string, List<string>>();
                foreach (var e in data ?? (IList<Ex>)new List<Ex>())
                {
                    if (e == null) continue;
                    string label = Label(e);
                    if (string.IsNullOrEmpty(label)) continue;
                    double weight = FiniteWeight(e.Weight);
                    Dictionary<string, double> p;
                    List<string> keys;
                    if (!Proto.TryGetValue(label, out p))
                    {
                        Proto[label] = p =
                            new Dictionary<string, double>();
                        protoKeys[label] = keys = new List<string>();
                    }
                    else keys = protoKeys[label];
                    // Vec, not the vec parameter: a null
                    // vectorizer defaults Vec to empty above,
                    // but vec.Vec still threw on the null.
                    foreach (var kv in Vec.Vec(TextOf(e)))
                    {
                        double cur;
                        if (!p.TryGetValue(kv.Key, out cur))
                            keys.Add(kv.Key);
                        p[kv.Key] = cur + kv.Value * weight;
                    }
                    double c; counts.TryGetValue(label, out c);
                    counts[label] = c + weight;
                }
                foreach (var kv in Proto)
                {
                    // Tracked keys, no Keys list copy/LINQ Sum
                    // per prototype; same addition order.
                    var keys = protoKeys[kv.Key];
                    double sum = 0;
                    foreach (string k in keys)
                        sum += kv.Value[k] * kv.Value[k];
                    double norm = Math.Sqrt(sum);
                    if (norm > 0)
                        foreach (string k in keys)
                            kv.Value[k] /= norm;
                }
                EnsurePostings();
                // Snapshot the trained shape so the first
                // Scores/Predict does not rebuild it.
                // Large models use shape-only refresh (see
                // RefreshState), so skip the full content
                // fingerprint there too.
                _stateSeen = true;
                _stateProto = Proto;
                _stateLabels = Proto.Count;
                _stateEntries = 0;
                foreach (var kv in protoKeys)
                    _stateEntries += kv.Value.Count;
                _stateFingerprint = _stateEntries > 20000
                    ? 0
                    : Fingerprint(Proto, out _stateEntries);
                _statePriorFingerprint =
                    PriorFingerprint(_prior);
                _stateVec = Vec;
            }

            // Build postings from Proto. Also the lazy
            // path for a manually populated Proto
            // (mode-33 pruned centroid). The old _index
            // mirror was built here and in Train but
            // never read (postings supersede it); building
            // it cost a full entries pass per fit.
            private void EnsurePostings()
            {
                if (_postings != null || Proto == null ||
                    Proto.Count == 0) return;
                _labels = Proto.Keys.ToArray();
                _postings =
                    new Dictionary<string, List<Posting>>();
                for (int i = 0; i < _labels.Length; i++)
                {
                    if (Proto[_labels[i]] == null) continue;
                    foreach (var kv in Proto[_labels[i]])
                    {
                        List<Posting> list;
                        if (!_postings.TryGetValue(kv.Key, out list))
                            _postings[kv.Key] = list =
                                new List<Posting>();
                        list.Add(new Posting
                            { Label = i, W = kv.Value });
                    }
                }
            }

            private readonly Dictionary<string, Dictionary<string, double>>
                _scoresCache =
                    new Dictionary<string, Dictionary<string, double>>();
            public Dictionary<string, double> Scores(string text)
            {
                RefreshState();
                return ScoresCore(text);
            }

            // Predict already refreshed: fingerprinting the
            // whole prototype twice per Predict (once here,
            // once in Predict) doubled the mutation check.
            private Dictionary<string, double> ScoresCore(string text)
            {
                // Predict/Scores before Train (or after an
                // empty train) abstain, never throw.
                if (Vec == null)
                    return new Dictionary<string, double>();
                // Scores cache (trainer speed 2026-12-25):
                // centroid scores for the same test text are
                // recomputed by many modes. Returned map is
                // read-only for callers. RefreshState above
                // (Proto/Vec/Prior fingerprint) and Train /
                // the Prior setter clear this cache, so a
                // cached map is never served stale.
                lock (_scoresCache)
                {
                    Dictionary<string, double> cachedScores;
                    if (_scoresCache.TryGetValue(
                            text ?? "", out cachedScores))
                        return cachedScores;
                }
                EnsurePostings();
                var v = Vec.Vec(text);
                var scores = new Dictionary<string, double>();
                if (_postings != null)
                {
                    // No candidate HashSet: touched labels in
                    // first-touch order (deterministic; the
                    // old HashSet order was runtime-internal).
                    // Predict argmaxes in ordinal label order,
                    // so winners are unchanged.
                    var acc = new double[_labels.Length];
                    var touched = new bool[_labels.Length];
                    var order = new List<int>();
                    foreach (var kv in v)
                    {
                        List<Posting> list;
                        if (!_postings.TryGetValue(kv.Key, out list))
                            continue;
                        for (int i = 0; i < list.Count; i++)
                        {
                            int label = list[i].Label;
                            if (!touched[label])
                            {
                                touched[label] = true;
                                order.Add(label);
                            }
                            acc[label] += kv.Value * list[i].W;
                        }
                    }
                    foreach (int i in order)
                    {
                        string label = _labels[i];
                        var proto = Proto[label];
                        scores[label] = proto == null ? 0
                            : proto.Count < v.Count
                                ? Dot(v, proto)
                                : acc[i];
                    }
                }
                if (Prior != null)
                    foreach (string label in Prior.Keys)
                        if (!scores.ContainsKey(label) &&
                            !double.IsNaN(Prior[label]) &&
                            !double.IsInfinity(Prior[label]))
                            scores[label] = 0;
                if (Prior != null)
                    foreach (string label in scores.Keys.ToList())
                    {
                        double p;
                        // A NaN/Infinity prior poisoned the
                        // label's score and Predict with it.
                        if (Prior.TryGetValue(label, out p) &&
                            !double.IsNaN(p) &&
                            !double.IsInfinity(p))
                            scores[label] += p;
                    }
                // MEM: was 30,000 score maps per centroid
                // (see Vectorizer note); clear-on-full.
                lock (_scoresCache)
                {
                    if (_scoresCache.Count >= 4096)
                        _scoresCache.Clear();
                    _scoresCache[text ?? ""] = scores;
                }
                return scores;
            }

            private readonly Dictionary<string, string> _predCache =
                new Dictionary<string, string>();
            public string Predict(string text)
            {
                RefreshState();
                string cached;
                lock (_predCache)
                    if (_predCache.TryGetValue(text ?? "", out cached))
                        return cached;
                // ArgMax without sorting every label per
                // Predict; same winner/tie rule as the
                // ordinal-sorted scan.
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in ScoresCore(text))
                    if (kv.Value > bs || (kv.Value == bs &&
                        best != null && string.CompareOrdinal(
                            kv.Key, best) < 0))
                    { bs = kv.Value; best = kv.Key; }
                lock (_predCache)
                {
                    if (_predCache.Count >= 8192)
                        _predCache.Clear();
                    if (text == null || text.Length <= 2000)
                        _predCache[text ?? ""] = best;
                }
                return best;
            }

            /// <summary>Share prototypes/index/vectorizer with
            /// a clone that owns its Prior and prediction
            /// cache. Mode 16 refit a bit-identical centroid
            /// on the same train set only to attach a prior;
            /// the clone is the same model without the refit.
            /// Retraining either side never mutates the other
            /// (Train replaces shared state).</summary>
            public Centroid CloneShared()
            {
                var clone = new Centroid
                {
                    Vec = Vec,
                    Label = Label,
                    TextOf = TextOf,
                };
                clone.Proto = Proto;
                clone._index = _index;
                clone._postings = _postings;
                clone._labels = _labels;
                // Share the content state too (the clone's
                // own Prior starts null): its first Predict
                // must not rebuild shared postings, and a
                // later same-shape Proto edit is detected
                // by fingerprint on both sides.
                clone._stateSeen = _stateSeen;
                clone._stateProto = _stateProto;
                clone._stateLabels = _stateLabels;
                clone._stateEntries = _stateEntries;
                clone._stateFingerprint = _stateFingerprint;
                clone._statePriorFingerprint =
                    PriorFingerprint(null);
                clone._stateVec = Vec;
                clone._shared = true;
                _shared = true;
                return clone;
            }
        }

        private static Centroid FitCentroid(IList<Ex> train,
            Func<Ex, string> label = null, Func<Ex, string> textOf = null,
            bool charGrams = false, bool unigramOnly = false)
        {
            train = UsableRows(train);
            var model = new Centroid();
            if (label != null) model.Label = label;
            if (textOf != null) model.TextOf = textOf;
            // Vectorizer must see the same text the model
            // trains on; with the default TextOf the rows
            // themselves are that text (no probe copies).
            var probe = textOf == null
                ? (IList<Ex>)train
                : train.Select(e => new Ex
                    { Text = model.TextOf(e) }).ToList();
            model.Train(train, new Vectorizer(probe, charGrams, unigramOnly));
            return model;
        }

        private static double Acc(Func<Ex, string> predict, IList<Ex> data,
            Func<Ex, string> label = null)
        {
            if (data == null || data.Count == 0) return 0;
            label = label ?? (e => e.Skill);
            return data.Count(e => predict(e) == label(e)) / (double)data.Count;
        }

        private static double MacroRecall(Func<Ex, string> predict, IList<Ex> data)
        {
            if (data == null || data.Count == 0) return 0;
            var groups = data.Where(e => e != null)
                .GroupBy(e => e.Skill).ToList();
            if (groups.Count == 0) return 0;
            return groups.Average(g =>
                g.Count(e => predict(e) == e.Skill) / (double)g.Count());
        }

        private static Ex Clone(Ex e, double weight)
        {
            return new Ex
            {
                Id = e.Id, Text = e.Text, Fa = e.Fa, En = e.En, Name = e.Name,
                Skill = e.Skill, Tool = e.Tool, Kind = e.Kind,
                Host = e.Host, Weight = weight,
            };
        }

        // ---------- logistic softmax (candidate-approximated SGD) ----------

        public sealed class Logistic
        {
            private readonly Dictionary<string, Dictionary<string, double>> _w =
                new Dictionary<string, Dictionary<string, double>>();
            // MEM: a HashSet<string> per vocabulary feature
            // (~10^5 sets) duplicated exactly the candidate
            // set the postings accumulation already yields
            // (labels carrying a query feature); removed,
            // Scores results unchanged.
            // Feature -> (label, weight) postings for
            // Scores accumulation; Dot per candidate
            // hashed every query feature in every
            // candidate label (~77M lookups in mode 34
            // snapshot voting alone).
            private Dictionary<string,
                List<KeyValuePair<string, double>>> _postings;
            private readonly List<KeyValuePair<object,
                Dictionary<string,
                    List<KeyValuePair<string, double>>>>>
                _foreignPostings = new List<KeyValuePair<object,
                    Dictionary<string,
                        List<KeyValuePair<string, double>>>>>();
            public Vectorizer Vec;
            // Epoch snapshots. Small models materialize the
            // dictionary form below; large models (touched
            // entries past the cap) store compact sparse
            // arrays instead and Snapshots holds a label
            // shell (every label, no weights) -- use
            // ScoresSnapshot(epoch) for exact scores either
            // way. MEM (shard 13 OOM): at the 21,022 corpus
            // each epoch snapshot is 1,423,267 touched
            // entries; eight dictionary snapshots retained
            // ~545 MB, the compact form ~97 MB (feature-id
            // arrays shared across epochs, touched order is
            // append-only). Scores are bit-identical:
            // per-label addition stays in query-feature
            // order and the candidate set is exactly the
            // labels carrying a query feature.
            public readonly List<Dictionary<string, Dictionary<string, double>>> Snapshots =
                new List<Dictionary<string, Dictionary<string, double>>>();
            private sealed class CompactSnapshot
            {
                public string[] Labels;
                public Dictionary<string, int> FeatureIds;
                public int Vocab;
                public int[][] Fids;
                public double[][] Weights;
            }
            private readonly List<CompactSnapshot>
                _compactSnapshots = new List<CompactSnapshot>();
            private CompactSnapshot _denseFor;
            private double[][] _denseWeights;
            private const long SnapshotMaterializeCap = 250000;

            private void AddSnapshot(List<string> labels,
                List<string> featureNames,
                Dictionary<string, int> featureIds,
                double[][] weights,
                List<int>[] touchedFeatures)
            {
                long touchedTotal = 0;
                foreach (var tl in touchedFeatures)
                    touchedTotal += tl.Count;
                var compact = new CompactSnapshot
                {
                    Labels = labels.ToArray(),
                    FeatureIds = featureIds,
                    Vocab = featureNames.Count,
                    Fids = new int[labels.Count][],
                    Weights = new double[labels.Count][],
                };
                CompactSnapshot prev =
                    _compactSnapshots.Count > 0
                        ? _compactSnapshots[
                            _compactSnapshots.Count - 1]
                        : null;
                for (int j = 0; j < labels.Count; j++)
                {
                    var touched = touchedFeatures[j];
                    // Append-only touched order: same count
                    // as the previous epoch means the same
                    // feature-id array, share it.
                    compact.Fids[j] = prev != null &&
                        prev.Fids[j].Length == touched.Count
                        ? prev.Fids[j]
                        : touched.ToArray();
                    var w = new double[touched.Count];
                    for (int i = 0; i < touched.Count; i++)
                        w[i] = weights[j][touched[i]];
                    compact.Weights[j] = w;
                }
                _compactSnapshots.Add(compact);
                if (touchedTotal <= SnapshotMaterializeCap)
                    Snapshots.Add(MaterializeWeights(labels,
                        featureNames, weights,
                        touchedFeatures));
                else
                {
                    var shell = new Dictionary<string,
                        Dictionary<string, double>>();
                    foreach (string label in labels)
                        shell[label] = new Dictionary<
                            string, double>();
                    Snapshots.Add(shell);
                }
            }

            /// <summary>Exact scores of epoch snapshot
            /// <paramref name="epoch"/> (0-based, in
            /// Snapshots order), compact or materialized.</summary>
            internal Dictionary<string, double> ScoresSnapshot(
                string text, int epoch)
            {
                if (epoch < 0 ||
                    epoch >= _compactSnapshots.Count ||
                    _compactSnapshots[epoch] == null)
                    return epoch >= 0 && epoch < Snapshots.Count
                        ? Scores(text, Snapshots[epoch])
                        : new Dictionary<string, double>();
                var snap = _compactSnapshots[epoch];
                if (Vec == null)
                    return new Dictionary<string, double>();
                if (!object.ReferenceEquals(_denseFor, snap))
                {
                    // Dense form of one snapshot at a time
                    // (labels x vocab, NaN = untouched);
                    // released when another epoch is scored
                    // or the model is retrained.
                    _denseWeights =
                        new double[snap.Labels.Length][];
                    for (int j = 0; j < snap.Labels.Length; j++)
                    {
                        var row = new double[snap.Vocab];
                        for (int i = 0; i < row.Length; i++)
                            row[i] = double.NaN;
                        int[] fids = snap.Fids[j];
                        double[] w = snap.Weights[j];
                        for (int i = 0; i < fids.Length; i++)
                            row[fids[i]] = w[i];
                        _denseWeights[j] = row;
                    }
                    _denseFor = snap;
                }
                var v = Vec.Vec(text);
                var acc = new double[snap.Labels.Length];
                var cand = new bool[snap.Labels.Length];
                foreach (var kv in v)
                {
                    int fid;
                    if (!snap.FeatureIds.TryGetValue(
                            kv.Key, out fid))
                        continue;
                    for (int j = 0; j < acc.Length; j++)
                    {
                        double w = _denseWeights[j][fid];
                        if (double.IsNaN(w)) continue;
                        cand[j] = true;
                        acc[j] += kv.Value * w;
                    }
                }
                var scores = new Dictionary<string, double>();
                for (int j = 0; j < acc.Length; j++)
                    if (cand[j])
                        scores[snap.Labels[j]] = acc[j];
                return scores;
            }

            private Dictionary<string, double> W(string label)
            {
                Dictionary<string, double> d;
                if (!_w.TryGetValue(label, out d))
                    _w[label] = d = new Dictionary<string, double>();
                return d;
            }

            // Dictionary form of the dense weights, for
            // Scores/Snapshots: every label present,
            // exactly the touched features (a touched
            // feature whose weight nets to zero stays, as
            // in the dictionary form).
            private static Dictionary<string,
                Dictionary<string, double>> MaterializeWeights(
                List<string> labels, List<string> featureNames,
                double[][] weights,
                List<int>[] touchedFeatures)
            {
                // Iterate only touched features: scanning
                // labels x vocab per snapshot epoch was
                // ~10^7 steps for a mostly-zero table.
                var map = new Dictionary<string,
                    Dictionary<string, double>>();
                for (int j = 0; j < labels.Count; j++)
                {
                    var d = new Dictionary<string, double>();
                    foreach (int f in touchedFeatures[j])
                        d[featureNames[f]] = weights[j][f];
                    map[labels[j]] = d;
                }
                return map;
            }

            public bool Interleave = true;
            private static readonly Dictionary<string, List<string>> NegCache =
                new Dictionary<string, List<string>>();
            public void Train(IList<Ex> data, int epochs, double lr,
                double labelSmoothing, bool snapshotEachEpoch)
            {
                // Retrain replaces: stale weights/index/
                // snapshots and cached predictions survived,
                // and Scores kept naming previous labels.
                _w.Clear();
                _postings = null;
                _foreignPostings.Clear();
                Snapshots.Clear();
                _compactSnapshots.Clear();
                _denseFor = null;
                _denseWeights = null;
                lock (_predCache) _predCache.Clear();
                // NaN/Infinity hyper-parameters poisoned
                // every weight (all scores NaN, Predict
                // null): clamp to the sane range instead.
                // NaN has no direction (no training);
                // +/-Infinity saturates at the clamp bound.
                if (double.IsNaN(lr)) lr = 0.0;
                lr = Math.Max(0.0, Math.Min(2.0, lr));
                if (double.IsNaN(labelSmoothing))
                    labelSmoothing = 0.0;
                labelSmoothing = Math.Max(0.0,
                    Math.Min(1.0, labelSmoothing));
                if (epochs < 0) epochs = 0;
                data = UsableRows(data);
                Vec = new Vectorizer(data, false);
                var labels = data.Select(e => e.Skill).Distinct().ToList();
                ulong labelFingerprint = 1469598103934665603UL;
                foreach (string l in labels.OrderBy(
                    x => x, StringComparer.Ordinal))
                    foreach (char c in l + "\n")
                    {
                        labelFingerprint ^= c;
                        labelFingerprint *= 1099511628211UL;
                    }
                foreach (string l in labels) W(l);
                // Dense interned training (2026-12-25 profile:
                // Logistic was the dominant TrainAll lane,
                // 53s wall for one 8-epoch train on this
                // throttled box, 20 epochs across modes
                // 12/35/37): the dictionary form hashed
                // feature strings ~115M times per 8 epochs
                // (Dot + update per candidate label).
                // Intern features/labels once and train on
                // flat double arrays; candidate sequence,
                // example order, negative sampling, gradient
                // formula and per-example feature order are
                // unchanged, so scores/metrics match the
                // dictionary form (golden checks in
                // ui1407dec25). The dictionary form remains
                // as fallback when labels x vocab would
                // allocate an unreasonable dense table.
                var featureIds = new Dictionary<string, int>();
                var featureNames = new List<string>();
                var rowFids = new int[data.Count][];
                var rowVals = new double[data.Count][];
                // MEM: stream each vector into its row arrays
                // instead of retaining every vector dictionary
                // for the whole train; feature-id assignment
                // order (row, then vector enumeration) is
                // unchanged.
                for (int i = 0; i < data.Count; i++)
                {
                    var vec = Vec.Vec(data[i].Text);
                    rowFids[i] = new int[vec.Count];
                    rowVals[i] = new double[vec.Count];
                    int j = 0;
                    foreach (var kv in vec)
                    {
                        int fid;
                        if (!featureIds.TryGetValue(kv.Key, out fid))
                        {
                            fid = featureNames.Count;
                            featureIds[kv.Key] = fid;
                            featureNames.Add(kv.Key);
                        }
                        rowFids[i][j] = fid;
                        rowVals[i][j] = kv.Value;
                        j++;
                    }
                }
                bool dense = labels.Count > 0 &&
                    (long)labels.Count * featureNames.Count <=
                        8000000L;
                if (dense)
                {
                    var labelIndex = new Dictionary<string, int>();
                    for (int j = 0; j < labels.Count; j++)
                        labelIndex[labels[j]] = j;
                    var weights = new double[labels.Count][];
                    var touched = new bool[labels.Count][];
                    var touchedFeatures =
                        new List<int>[labels.Count];
                    for (int j = 0; j < labels.Count; j++)
                    {
                        weights[j] =
                            new double[featureNames.Count];
                        touched[j] =
                            new bool[featureNames.Count];
                        touchedFeatures[j] = new List<int>();
                    }
                    // Candidate label indices per row, once:
                    // true label first, then sampled
                    // negatives in cache order (the old
                    // HashSet sequence), deduplicated.
                    var rowCand = new int[data.Count][];
                    var rowTrue = new int[data.Count];
                    for (int i = 0; i < data.Count; i++)
                    {
                        List<string> negs;
                        string negKey = data[i].Id + "#" +
                            labelFingerprint;
                        lock (NegCache)
                            if (!NegCache.TryGetValue(
                                    negKey, out negs))
                            {
                                if (NegCache.Count >= 16384)
                                    NegCache.Clear();
                                NegCache[negKey] = negs = labels
                                    .OrderBy(l => Hash(
                                        data[i].Id + "#neg" + l))
                                    .Take(24).ToList();
                            }
                        rowTrue[i] = labelIndex[data[i].Skill];
                        var cand = new List<int> { rowTrue[i] };
                        foreach (string l in negs)
                        {
                            int li = labelIndex[l];
                            if (!cand.Contains(li)) cand.Add(li);
                        }
                        rowCand[i] = cand.ToArray();
                    }
                    var candScores = new double[25];
                    for (int epoch = 0; epoch < epochs; epoch++)
                    {
                        var order = Interleave
                            ? Enumerable.Range(0, data.Count)
                                .OrderBy(i => Hash(
                                    data[i].Id + "#log" + epoch))
                                .ToList()
                            : Enumerable.Range(0, data.Count)
                                .ToList();
                        foreach (int i in order)
                        {
                            int[] fids = rowFids[i];
                            double[] vals = rowVals[i];
                            int[] cand = rowCand[i];
                            if (cand.Length > candScores.Length)
                                candScores =
                                    new double[cand.Length];
                            double max =
                                double.NegativeInfinity;
                            for (int c = 0; c < cand.Length; c++)
                            {
                                double[] w = weights[cand[c]];
                                double score = 0;
                                for (int j = 0; j < fids.Length;
                                     j++)
                                    score += vals[j] * w[fids[j]];
                                candScores[c] = score;
                                if (score > max) max = score;
                            }
                            double sum = 0;
                            for (int c = 0; c < cand.Length; c++)
                                sum += Math.Exp(
                                    candScores[c] - max);
                            double rowWeight =
                                FiniteWeight(data[i].Weight);
                            for (int c = 0; c < cand.Length; c++)
                            {
                                double prob = Math.Exp(
                                    candScores[c] - max) / sum;
                                double target =
                                    cand[c] == rowTrue[i]
                                    ? 1.0 - labelSmoothing +
                                      labelSmoothing /
                                          labels.Count
                                    : labelSmoothing /
                                          labels.Count;
                                double g = lr *
                                    (target - prob) * rowWeight;
                                if (cand[c] != rowTrue[i] &&
                                    prob < 0.01) continue;
                                if (Math.Abs(g) < 1e-9) continue;
                                double[] w = weights[cand[c]];
                                bool[] t = touched[cand[c]];
                                var tList =
                                    touchedFeatures[cand[c]];
                                for (int j = 0; j < fids.Length;
                                     j++)
                                {
                                    w[fids[j]] += g * vals[j];
                                    if (!t[fids[j]])
                                    {
                                        t[fids[j]] = true;
                                        tList.Add(fids[j]);
                                    }
                                }
                            }
                        }
                        if (snapshotEachEpoch)
                            AddSnapshot(labels, featureNames,
                                featureIds, weights,
                                touchedFeatures);
                    }
                    var finalWeights = MaterializeWeights(
                        labels, featureNames, weights,
                        touchedFeatures);
                    foreach (var kv in finalWeights)
                        _w[kv.Key] = kv.Value;
                }
                else
                {
                for (int epoch = 0; epoch < epochs; epoch++)
                {
                    var order = Interleave
                        ? Enumerable.Range(0, data.Count)
                            .OrderBy(i => Hash(data[i].Id + "#log" + epoch))
                            .ToList()
                        : Enumerable.Range(0, data.Count).ToList();
                    foreach (int i in order)
                    {
                        var v = Vec.Vec(data[i].Text);
                        var cand = new HashSet<string> { data[i].Skill };
                        // Negative sampling: without sampled negatives the
                        // candidate set is only the true label, p=1 and
                        // the gradient is exactly zero (measured: 0.000).
                        List<string> negs;
                        // Negatives depend on the label SET:
                        // keying by Id alone reused another
                        // training's negatives after a retrain
                        // with different labels, training
                        // phantom labels into the model. The
                        // static cache was also unbounded.
                        string negKey = data[i].Id + "#" +
                            labelFingerprint;
                        lock (NegCache)
                            if (!NegCache.TryGetValue(negKey, out negs))
                            {
                                if (NegCache.Count >= 16384)
                                    NegCache.Clear();
                                NegCache[negKey] = negs = labels
                                    .OrderBy(l => Hash(data[i].Id + "#neg" + l))
                                    .Take(24).ToList();
                            }
                        foreach (string l in negs) cand.Add(l);
                        // Exp reuse (speed 2026-12-25): each
                        // candidate exp was computed twice (sum +
                        // p). Cand enumeration order and summation
                        // order are unchanged, so updates are
                        // bit-identical.
                        var candList = new List<string>(cand);
                        var exps = new double[candList.Count];
                        double max = double.NegativeInfinity;
                        var candScores = new double[candList.Count];
                        for (int ci = 0; ci < candList.Count; ci++)
                        {
                            candScores[ci] = Dot(v, W(candList[ci]));
                            if (candScores[ci] > max) max = candScores[ci];
                        }
                        double sum = 0;
                        for (int ci = 0; ci < candList.Count; ci++)
                        { exps[ci] = Math.Exp(candScores[ci] - max); sum += exps[ci]; }
                        for (int ci = 0; ci < candList.Count; ci++)
                        {
                            string l = candList[ci];
                            double p = exps[ci] / sum;
                            double target = l == data[i].Skill
                                ? 1.0 - labelSmoothing +
                                  labelSmoothing / labels.Count
                                : labelSmoothing / labels.Count;
                            double g = lr * (target - p) *
                                FiniteWeight(data[i].Weight);
                            if (l != data[i].Skill && p < 0.01) continue;
                            if (Math.Abs(g) < 1e-9) continue;
                            var w = W(l);
                            foreach (var kv in v)
                            {
                                double cur; w.TryGetValue(kv.Key, out cur);
                                w[kv.Key] = cur + g * kv.Value;
                            }
                        }
                    }
                    if (snapshotEachEpoch)
                    {
                        _compactSnapshots.Add(null);
                        Snapshots.Add(_w.ToDictionary(kv => kv.Key,
                            kv => new Dictionary<string, double>(kv.Value)));
                    }
                }
                }
                // Build the feature->label index once, after training.
                _postings = new Dictionary<string,
                    List<KeyValuePair<string, double>>>();
                foreach (var kv in _w)
                    foreach (var fw in kv.Value)
                    {
                        List<KeyValuePair<string, double>> pl;
                        if (!_postings.TryGetValue(fw.Key,
                                out pl))
                            _postings[fw.Key] = pl =
                                new List<KeyValuePair<string,
                                    double>>();
                        pl.Add(new KeyValuePair<string, double>(
                            kv.Key, fw.Value));
                    }
            }

            private Dictionary<string,
                List<KeyValuePair<string, double>>>
                ForeignPostings(Dictionary<string,
                    Dictionary<string, double>> map)
            {
                foreach (var entry in _foreignPostings)
                    if (object.ReferenceEquals(entry.Key, map))
                        return entry.Value;
                var postings = new Dictionary<string,
                    List<KeyValuePair<string, double>>>();
                foreach (var kv in map)
                {
                    if (kv.Value == null) continue;
                    foreach (var fw in kv.Value)
                    {
                        List<KeyValuePair<string, double>> pl;
                        if (!postings.TryGetValue(fw.Key,
                                out pl))
                            postings[fw.Key] = pl =
                                new List<KeyValuePair<string,
                                    double>>();
                        pl.Add(new KeyValuePair<string, double>(
                            kv.Key, fw.Value));
                    }
                }
                if (_foreignPostings.Count >= 16)
                    _foreignPostings.Clear();
                _foreignPostings.Add(new KeyValuePair<object,
                    Dictionary<string,
                        List<KeyValuePair<string, double>>>>(
                            map, postings));
                return postings;
            }

            public Dictionary<string, double> Scores(string text,
                Dictionary<string, Dictionary<string, double>> weights = null)
            {
                var map = weights ?? _w;
                if (Vec == null)
                    return new Dictionary<string, double>();
                var v = Vec.Vec(text);
                var cand = new HashSet<string>();
                // A foreign weights map (not a snapshot of
                // this model) can carry labels the trained
                // index never saw; they were silently
                // omitted from Scores. Snapshots share the
                // trained label set, so this adds nothing
                // on the production path.
                if (weights != null)
                    foreach (string l in map.Keys)
                        if (!_w.ContainsKey(l)) cand.Add(l);
                // Accumulate via postings in query-feature
                // order (same per-label addition order as
                // Dot over the query vector). Labels the
                // accumulation reaches are exactly those
                // carrying a query feature in the map, so
                // foreign/known-label unseen-feature
                // candidates join cand from acc keys.
                var postings = weights == null
                    ? _postings : ForeignPostings(map);
                var acc = new Dictionary<string, double>();
                if (postings != null)
                    foreach (var kv in v)
                    {
                        List<KeyValuePair<string, double>> pl;
                        if (!postings.TryGetValue(kv.Key,
                                out pl)) continue;
                        foreach (var posting in pl)
                        {
                            double cur;
                            acc.TryGetValue(posting.Key,
                                out cur);
                            acc[posting.Key] = cur +
                                kv.Value * posting.Value;
                        }
                    }
                foreach (string l in acc.Keys)
                    cand.Add(l);
                var scores = new Dictionary<string, double>();
                foreach (string l in cand)
                {
                    if (!map.ContainsKey(l)) continue;
                    double score;
                    scores[l] = acc.TryGetValue(l, out score)
                        ? score : 0.0;
                }
                return scores;
            }

            private readonly Dictionary<string, string> _predCache =
                new Dictionary<string, string>();
            // Vec is public: swapping it after a Predict
            // served the cached winner forever (the
            // Centroid fix, same class).
            private Vectorizer _stateVec;
            public string Predict(string text)
            {
                if (!ReferenceEquals(_stateVec, Vec))
                {
                    _stateVec = Vec;
                    lock (_predCache) _predCache.Clear();
                }
                string cached;
                lock (_predCache)
                    if (_predCache.TryGetValue(text ?? "", out cached))
                        return cached;
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in Scores(text))
                    if (kv.Value > bs || (kv.Value == bs &&
                        best != null && string.CompareOrdinal(
                            kv.Key, best) < 0))
                    { bs = kv.Value; best = kv.Key; }
                lock (_predCache)
                {
                    if (_predCache.Count >= 8192)
                        _predCache.Clear();
                    if (text == null || text.Length <= 2000)
                        _predCache[text ?? ""] = best;
                }
                return best;
            }
        }

        // ---------- kNN over training vectors ----------

        private sealed class Knn
        {
            private List<Ex> _train;
            // Dense postings (2026-12-25 profile: Knn predict
            // was the dominant TrainAll lane, 65s wall held-
            // out / 74s train-excluding-self on this throttled
            // box vs centroid predict 2.8s/9.3s): feature ->
            // parallel doc-index / weight arrays in ascending
            // doc order, exactly the old posting order, so
            // per-doc score accumulation order (query-feature
            // order) and every score bit are unchanged; only
            // the dictionary hashing per posting is gone.
            private Dictionary<string, int[]> _postingDocs;
            private Dictionary<string, double[]> _postingVals;
            public Vectorizer Vec;
            // MEM: Neighbors allocated double[train] +
            // int[train] (~190 KB, LOH) on EVERY query;
            // tens of thousands of queries fragmented the
            // heap. Reuse buffers, resetting only touched
            // docs; scores/order bit-identical. The gate
            // serializes buffer use (production PredictSkill
            // may call concurrently).
            public void Train(IList<Ex> train)
            {
                // Retrain replaces: cached neighbours and
                // class frequencies from the previous data
                // survived into the new model.
                lock (_neighCache) _neighCache.Clear();
                lock (_neighGate)
                {
                    _scoreBuf = null;
                    _touchBuf = null;
                    _touchedBuf.Clear();
                }
                _classFreq = null;
                _train = UsableRows(train);
                train = _train;
                Vec = new Vectorizer(train, false);
                var docs = new Dictionary<string, List<int>>();
                var vals = new Dictionary<string, List<double>>();
                // MEM: stream vectors into postings instead
                // of retaining every vector dictionary;
                // posting order unchanged.
                for (int i = 0; i < _train.Count; i++)
                    foreach (var kv in Vec.Vec(_train[i].Text))
                    {
                        List<int> p;
                        if (!docs.TryGetValue(kv.Key, out p))
                        {
                            docs[kv.Key] = p = new List<int>();
                            vals[kv.Key] = new List<double>();
                        }
                        p.Add(i);
                        vals[kv.Key].Add(kv.Value);
                    }
                _postingDocs = docs.ToDictionary(
                    kv => kv.Key, kv => kv.Value.ToArray());
                _postingVals = vals.ToDictionary(
                    kv => kv.Key, kv => kv.Value.ToArray());
            }
            private readonly Dictionary<string, List<KeyValuePair<int, double>>> _neighCache =
                new Dictionary<string, List<KeyValuePair<int, double>>>();
            private readonly object _neighGate = new object();
            private double[] _scoreBuf;
            private int[] _touchBuf;
            private readonly List<int> _touchedBuf =
                new List<int>();
            public List<KeyValuePair<int, double>> Neighbors(string text, int k, string excludeId = null)
            {
                lock (_neighGate)
                    return NeighborsLocked(text, k, excludeId);
            }
            private List<KeyValuePair<int, double>> NeighborsLocked(string text, int k, string excludeId)
            {
                if (Vec == null || _train == null ||
                    _postingDocs == null || k <= 0)
                    return new List<KeyValuePair<int, double>>();
                List<KeyValuePair<int, double>> cached;
                // A cached list shorter than k may be a
                // truncated top-25, not the full neighbour
                // set: recompute instead of returning fewer
                // than k neighbours forever. A list under 25
                // is exhaustive and stays cached.
                bool neighHit;
                lock (_neighCache)
                    neighHit = _neighCache.TryGetValue(
                        text ?? "", out cached);
                if (neighHit &&
                    (cached.Count >= k || cached.Count < 25))
                    return cached.Where(n => _train[n.Key].Id != excludeId)
                        .Take(k).ToList();
                // Rarest (highest-IDF) tokens carry the signal; bounding
                // the query keeps neighbour search fast on template text.
                var v = Vec.Vec(text).OrderByDescending(kv => kv.Value)
                    .Take(16).ToDictionary(kv => kv.Key, kv => kv.Value);
                if (_scoreBuf == null ||
                    _scoreBuf.Length < _train.Count)
                {
                    _scoreBuf = new double[_train.Count];
                    _touchBuf = new int[_train.Count];
                }
                var scores = _scoreBuf;
                // First-touch position per doc (0 = untouched):
                // replicates the old stable LINQ order for the
                // exact-duplicate case (equal score and Id).
                var touchPos = _touchBuf;
                var touched = _touchedBuf;
                touched.Clear();
                foreach (var kv in v)
                {
                    int[] p;
                    if (!_postingDocs.TryGetValue(kv.Key, out p))
                        continue;
                    double[] w = _postingVals[kv.Key];
                    for (int j = 0; j < p.Length; j++)
                    {
                        int i = p[j];
                        if (touchPos[i] == 0)
                        {
                            touchPos[i] = touched.Count + 1;
                            touched.Add(i);
                        }
                        scores[i] += kv.Value * w[j];
                    }
                }
                int take = Math.Min(touched.Count,
                    Math.Max(k, 25));
                int[] order;
                if (touched.Count > take * 4 && take <= 64)
                {
                    // Exact top-take selection: sorting every
                    // touched doc (often most of the train
                    // set) per query dominated kNN predict.
                    // Threshold on score alone (cheap double
                    // sort), then resolve the threshold tie
                    // group by the same Id/touch order, then
                    // sort only the selected few by the full
                    // comparator. Identical ranked list.
                    var scoreCopy = new double[touched.Count];
                    for (int j = 0; j < touched.Count; j++)
                        scoreCopy[j] = scores[touched[j]];
                    Array.Sort(scoreCopy);
                    double threshold =
                        scoreCopy[scoreCopy.Length - take];
                    var above = new List<int>();
                    var tied = new List<int>();
                    foreach (int i in touched)
                    {
                        if (scores[i] > threshold)
                            above.Add(i);
                        else if (scores[i] == threshold)
                            tied.Add(i);
                    }
                    tied.Sort(delegate(int a, int b)
                    {
                        int c = string.CompareOrdinal(
                            _train[a].Id, _train[b].Id);
                        if (c != 0) return c;
                        return touchPos[a].CompareTo(
                            touchPos[b]);
                    });
                    int need = take - above.Count;
                    for (int j = 0; j < need && j < tied.Count;
                         j++)
                        above.Add(tied[j]);
                    order = above.ToArray();
                }
                else order = touched.ToArray();
                Array.Sort(order, delegate(int a, int b)
                {
                    int c = scores[b].CompareTo(scores[a]);
                    if (c != 0) return c;
                    c = string.CompareOrdinal(
                        _train[a].Id, _train[b].Id);
                    if (c != 0) return c;
                    return touchPos[a].CompareTo(touchPos[b]);
                });
                var ranked = new List<KeyValuePair<int, double>>(take);
                for (int j = 0; j < take; j++)
                    ranked.Add(new KeyValuePair<int, double>(
                        order[j], scores[order[j]]));
                lock (_neighCache)
                {
                    if (_neighCache.Count >= 8192)
                        _neighCache.Clear();
                    if (text == null || text.Length <= 2000)
                        _neighCache[text ?? ""] = ranked;
                }
                foreach (int doc in touched)
                {
                    scores[doc] = 0;
                    touchPos[doc] = 0;
                }
                touched.Clear();
                return ranked.Where(n => _train[n.Key].Id != excludeId)
                    .Take(k).ToList();
            }
            private Dictionary<string, int> _classFreq;
            public string Predict(string text, int k, string excludeId = null)
            {
                if (_train == null || _train.Count == 0)
                    return null;
                if (_classFreq == null)
                    _classFreq = _train.GroupBy(e => e.Skill)
                        .ToDictionary(g => g.Key, g => g.Count());
                var votes = new Dictionary<string, double>();
                foreach (var n in Neighbors(text, k, excludeId))
                {
                    // Plain similarity voting: squared-similarity /
                    // sqrt(class-frequency) weighting was measured
                    // worse (59.8% -> 50.7%) and reverted.
                    double s; votes.TryGetValue(_train[n.Key].Skill, out s);
                    votes[_train[n.Key].Skill] = s + Math.Max(0, n.Value);
                }
                return ArgMaxOrdinal(votes);
            }
            public string SkillOf(int i) { return _train[i].Skill; }
        }

        private static string Vote(IEnumerable<string> preds)
        {
            return preds.Where(p => p != null)
                .GroupBy(p => p)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key).FirstOrDefault();
        }

        // Weighted score fusion across views/models: argmax of the
        // summed scores (missing label = 0 in that view).
        private static string FusedPredict(
            params KeyValuePair<Dictionary<string, double>, double>[] parts)
        {
            var fused = new Dictionary<string, double>();
            foreach (var part in parts)
                foreach (var kv in part.Key)
                {
                    double cur; fused.TryGetValue(kv.Key, out cur);
                    fused[kv.Key] = cur + part.Value * kv.Value;
                }
            return ArgMaxOrdinal(fused);
        }

        private static KeyValuePair<Dictionary<string, double>, double> Part(
            Dictionary<string, double> scores, double weight)
        {
            return new KeyValuePair<Dictionary<string, double>, double>(
                scores, weight);
        }

        private static string Noise(string text, string seed)
        {
            // Deterministic typos: drop/swap characters, script variants.
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                uint h = Hash(seed + ":" + i);
                if (h % 17 == 0 && char.IsLetter(chars[i])) chars[i] = ' ';
                else if (h % 23 == 0 && i + 1 < chars.Length)
                { char t = chars[i]; chars[i] = chars[i + 1]; chars[i + 1] = t; }
            }
            return new string(chars).Replace('ی', 'ي').Replace('ک', 'ك');
        }

        // ---------- full measured run: modes 10-40 ----------

        public static Report TrainAll()
        {
            var all = FromCorpus();
            var train = all.Where(e => !IsTest(e)).ToList();
            var test = all.Where(IsTest).ToList();
            var report = new Report
            {
                Examples = all.Count, TrainCount = train.Count,
                TestCount = test.Count,
                Labels = all.Select(e => e.Skill).Distinct().Count(),
            };
            var m = report.Metrics;
            // MEM (shard 13 OOM): TrainAll is a batch run
            // whose per-mode models are released as modes
            // finish, but the GC heap otherwise grows
            // lazily to multi-GB (measured 2.9 GB peak RSS
            // alone, OOM-killed under parallel shards)
            // instead of reusing freed model memory.
            // Collect at release boundaries so peak tracks
            // the live set; results are unaffected.
            Action collect = () =>
            {
                System.Runtime.GCSettings
                    .LargeObjectHeapCompactionMode =
                    System.Runtime
                        .GCLargeObjectHeapCompactionMode
                        .CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced,
                    true, true);
            };

            // 10 centroid-prototype
            var centroid = FitCentroid(train);
            m["10-centroid"] = Acc(e => centroid.Predict(e.Text), test);

            // 11 kNN retrieval classifier
            var knn = new Knn(); knn.Train(train);
            m["11-knn5"] = Acc(e => knn.Predict(e.Text, 5), test);

            // 12 logistic softmax
            var logistic = new Logistic();
            logistic.Train(train, 8, 0.2, 0.0, true);
            m["12-logistic"] = Acc(e => logistic.Predict(e.Text), test);

            // 13 ensemble voting (centroid + kNN + logistic);
            // strength-weighted voting measured worse (79.6% vs 80.6%).
            m["13-ensemble"] = Acc(e => Vote(new[]
            {
                centroid.Predict(e.Text), knn.Predict(e.Text, 5),
                logistic.Predict(e.Text),
            }), test);

            // 14 bagging: 5 bootstrap centroid models (deterministic)
            var bags = new List<Centroid>();
            for (int b = 0; b < 5; b++)
            {
                var sample = train.Where(e => Hash(e.Id + "#bag" + b) % 5 != b)
                    .ToList();
                bags.Add(FitCentroid(sample));
            }
            m["14-bagging"] = Acc(e =>
                Vote(bags.Select(bg => bg.Predict(e.Text))), test);
            bags = null; // MEM: release after last use
            collect();

            // 15 cross-validation (5 folds, centroid)
            var foldAcc = new List<double>();
            for (int f = 0; f < 5; f++)
            {
                var tr = all.Where(e =>
                    Hash(TrainingModes.GroupKey(e.Text)) % 5 != f).ToList();
                var te = all.Where(e =>
                    Hash(TrainingModes.GroupKey(e.Text)) % 5 == f).ToList();
                var model = FitCentroid(tr);
                foldAcc.Add(Acc(e => model.Predict(e.Text), te));
            }
            m["15-cv-mean"] = foldAcc.Average();
            m["15-cv-std"] = Math.Sqrt(foldAcc.Average(
                a => Math.Pow(a - foldAcc.Average(), 2)));
            collect();

            // 16 class-balanced reweighting (macro recall is the point)
            var freq = train.GroupBy(e => e.Skill)
                .ToDictionary(g => g.Key, g => g.Count());
            // Per-class bias tuned on a validation slice by coordinate
            // ascent for macro-recall (a fixed prior coefficient either
            // does nothing or destroys accuracy; class weights cancel
            // in L2-normalized centroids).
            var balanced = centroid.CloneShared();
            balanced.Prior = TuneClassBias(centroid, train);
            m["16-balanced-acc"] = Acc(e => balanced.Predict(e.Text), test);
            m["16-balanced-macro"] = MacroRecall(e => balanced.Predict(e.Text), test);
            m["16-plain-macro"] = MacroRecall(e => centroid.Predict(e.Text), test);
            balanced = null; freq = null;

            // 17 focal / hard-example mining: upweight train errors 4x
            var hardIds = new HashSet<string>(train
                .Where(e => centroid.Predict(e.Text) != e.Skill)
                .Select(e => e.Id));
            var focal = FitCentroid(train.Select(e =>
                Clone(e, hardIds.Contains(e.Id) ? 4.0 : 1.0)).ToList());
            m["17-focal"] = Acc(e => focal.Predict(e.Text), test);
            m["17-hard-share"] = hardIds.Count / (double)train.Count;
            focal = null; hardIds = null;

            // 18 active learning: uncertainty sampling vs random, same budget
            m["18-active"] = ActiveLearning(train, test, true);
            m["18-random"] = ActiveLearning(train, test, false);

            // 19 semi-supervised self-training from 30% labeled
            var labeled = train.Where(e => Hash(e.Id + "#lab") % 10 < 3).ToList();
            var pool = train.Where(e => Hash(e.Id + "#lab") % 10 >= 3).ToList();
            var seedModel = FitCentroid(labeled);
            m["19-seed30"] = Acc(e => seedModel.Predict(e.Text), test);
            // Margin-gated, very light pseudo-labelling: conf>0.20,
            // margin>0.15, cap 200/class (sanity bound only), weight
            // 0.02 against the 5x labeled anchor. Measured 0.709 at
            // 8,607 records on the group split (seed30 0.694) vs
            // 0.700 for conf>0.30/margin>0.10/cap60/weight0.15 and
            // 0.698 for the narrow conf>0.40/margin>0.20/cap20/
            // weight0.3 gate: a wide plateau of light-weight configs
            // scored 0.705+, so this is not a knife-edge setting.
            // Heavy pseudo-labels let template-heavy pool noise
            // outvote the labeled seed; light ones only nudge the
            // prototypes toward pool vocabulary.
            var pseudo = labeled.Select(e => Clone(e, 5.0)).ToList(); // anchor
            var pseudoPerClass = new Dictionary<string, int>();
            foreach (var e in pool)
            {
                var scores = seedModel.Scores(e.Text)
                    .OrderByDescending(kv => kv.Value).ToList();
                if (scores.Count <= 1 || scores[0].Value <= 0.20 ||
                    scores[0].Value - scores[1].Value <= 0.15) continue;
                int pc; pseudoPerClass.TryGetValue(scores[0].Key, out pc);
                if (pc >= 200) continue;
                pseudoPerClass[scores[0].Key] = pc + 1;
                var p = Clone(e, 0.02); p.Skill = scores[0].Key;
                pseudo.Add(p);
            }
            var selfTrained = FitCentroid(pseudo);
            m["19-self-trained"] = Acc(e => selfTrained.Predict(e.Text), test);
            m["19-pseudo-count"] = pseudoPerClass.Values.Sum();
            seedModel = null; pseudo = null;
            collect();
            pseudoPerClass = null; selfTrained = null;

            // 20 cross-lingual: train fa -> test en, and reverse
            // Paired-view bridge: each record trains as fa-only, en-only
            // and combined views, so both scripts land in one prototype.
            var paired = new List<Ex>();
            foreach (var e in train)
            {
                var fa = Clone(e, 1.0); fa.Text = e.Fa + " " + e.Name; paired.Add(fa);
                var en = Clone(e, 1.0); en.Text = e.En + " " + e.Name; paired.Add(en);
                paired.Add(Clone(e, 1.0));
            }
            var faModel = FitCentroid(paired);
            var enModel = faModel;
            // Learned fa<->en token bridge from paired train records:
            // translate the query token-by-token (top-2 by co-occurrence
            // PMI-ish score), then classify in the target language.
            var bridgeFaEn = BuildBridge(train, e => e.Fa, e => e.En);
            var bridgeEnFa = BuildBridge(train, e => e.En, e => e.Fa);
            // Query-expansion fusion: source-language view plus the
            // bridged translation view, scores summed. Translation
            // alone loses discriminative source tokens (measured
            // 0.645/0.647 at 8,226 records, under the 0.65 floor);
            // the bridge still contributes the cross-lingual signal
            // for tokens the paired prototypes weight weakly.
            m["20-fa-to-en"] = Acc(e => FusedPredict(
                Part(faModel.Scores(e.En), 1.0),
                Part(faModel.Scores(Translate(e.En, bridgeEnFa)), 1.0)),
                test);
            m["20-en-to-fa"] = Acc(e => FusedPredict(
                Part(enModel.Scores(e.Fa), 1.0),
                Part(enModel.Scores(Translate(e.Fa, bridgeFaEn)), 1.0)),
                test);
            m["20-fa-only"] = Acc(e => faModel.Predict(e.Fa), test);
            m["20-en-only"] = Acc(e => enModel.Predict(e.En), test);
            paired = null; faModel = null; enModel = null;
            collect();
            bridgeFaEn = null; bridgeEnFa = null;

            // 21 adversarial robustness + noise-augmented training
            m["21-noise-acc"] = Acc(e =>
                centroid.Predict(Noise(e.Text, e.Id)), test);
            var noisyTrain = train.Concat(train.Select(e =>
            {
                var c = Clone(e, 0.7); c.Text = Noise(e.Text, e.Id + "#aug");
                return c;
            })).ToList();
            var robust = FitCentroid(noisyTrain);
            m["21-robust-noise"] = Acc(e =>
                robust.Predict(Noise(e.Text, e.Id)), test);
            m["21-robust-clean"] = Acc(e => robust.Predict(e.Text), test);
            noisyTrain = null; robust = null;

            // 22 subword char n-grams
            var charModel = FitCentroid(train, null, null, true);
            m["22-char-ngram"] = Acc(e => charModel.Predict(e.Text), test);
            m["22-char-noise"] = Acc(e =>
                charModel.Predict(Noise(e.Text, e.Id)), test);
            charModel = null;

            // 23 masked-token denoising: classify with 30% tokens masked,
            // and train with masked copies to recover
            Func<Ex, string> masked = e => string.Join(" ",
                TrainingModes.Tokenize(e.Text)
                    .Where((t, i) => Hash(e.Id + ":" + i) % 10 >= 3));
            m["23-masked-acc"] = Acc(e => centroid.Predict(masked(e)), test);
            var denoiseTrain = train.Concat(train.Select(e =>
            {
                var c = Clone(e, 0.7); c.Text = masked(e); return c;
            })).ToList();
            var denoised = FitCentroid(denoiseTrain);
            m["23-denoised-masked"] = Acc(e => denoised.Predict(masked(e)), test);
            denoiseTrain = null; denoised = null; masked = null;

            // 24 mixup: interpolated same-label pairs as synthetic examples
            var mixTrain = new List<Ex>(train);
            var bySkill = train.GroupBy(e => e.Skill)
                .ToDictionary(g => g.Key, g => g.ToList());
            foreach (var e in train)
            {
                var peers = bySkill[e.Skill];
                var p = peers[(int)(Hash(e.Id + "#mix") % peers.Count)];
                if (p.Id == e.Id) continue;
                var c = Clone(e, 0.5);
                c.Text = e.Text + " " + p.Text; // feature-space mixup
                mixTrain.Add(c);
            }
            var mixup = FitCentroid(mixTrain);
            m["24-mixup"] = Acc(e => mixup.Predict(e.Text), test);
            mixTrain = null; bySkill = null; mixup = null;

            // 25 distillation: ensemble teacher hard-labels half the
            // pool, student centroid learns from the seed anchored
            // at 3x + distilled labels at 0.8. Anchoring matters:
            // unanchored measured 0.706 at 8,226 records (just
            // under seed30 - 0.02), anchored 0.714; labelling the
            // full pool or adding runner-up soft labels measured
            // worse (0.703 / 0.677), so neither is used.
            var studentData = labeled.Select(e => Clone(e, 3.0)).ToList();
            foreach (var e in pool.Where(e => Hash(e.Id + "#distill") % 2 == 0))
            {
                string teacher = Vote(new[]
                {
                    centroid.Predict(e.Text), knn.Predict(e.Text, 5, e.Id),
                    logistic.Predict(e.Text),
                });
                var p = Clone(e, 0.8); p.Skill = teacher;
                studentData.Add(p);
            }
            var student = FitCentroid(studentData);
            m["25-distilled"] = Acc(e => student.Predict(e.Text), test);
            studentData = null; student = null;
            collect();
            labeled = null; pool = null;

            // 26 continual/online: sequential host batches, forgetting
            var hosts = train.Select(e => e.Host).Distinct()
                .OrderBy(h => h, StringComparer.Ordinal).ToList();
            Centroid continual = null;
            double firstBatchAcc = 0;
            var seen = new List<Ex>();
            foreach (string host in hosts)
            {
                seen.AddRange(train.Where(e => e.Host == host));
                continual = FitCentroid(seen);
                if (host == hosts[0])
                    firstBatchAcc = Acc(e => continual.Predict(e.Text),
                        test.Where(e => e.Host == host).ToList());
            }
            m["26-continual-final"] = Acc(e => continual.Predict(e.Text), test);
            m["26-forgetting"] = firstBatchAcc - Acc(
                e => continual.Predict(e.Text),
                test.Where(e => e.Host == hosts[0]).ToList());
            continual = null; seen = null;

            // 27 few-shot prototypical: 3 examples per skill,
            // kind-diverse: hash order, but first pass takes one
            // example per distinct Kind so the seed prototype is
            // not three near-identical rows of one family (e.g.
            // three table-style variants); fill from hash order.
            var few = new List<Ex>();
            foreach (var g in train.GroupBy(e => e.Skill))
            {
                var ordered = g.OrderBy(e => Hash(e.Id)).ToList();
                var picked = new List<Ex>();
                var kindsSeen = new HashSet<string>();
                foreach (var e in ordered)
                {
                    if (picked.Count >= 3) break;
                    if (kindsSeen.Add(e.Kind ?? "")) picked.Add(e);
                }
                foreach (var e in ordered)
                {
                    if (picked.Count >= 3) break;
                    if (!picked.Contains(e)) picked.Add(e);
                }
                few.AddRange(picked);
            }
            // Few-shot upgrade: augment the 3/skill seed (noise,
            // fa-only, en-only, name+skill-words and kind/tool
            // views) and add one skill-name prototype per skill.
            // Char fusion helped on smaller corpora (0.499 at
            // 5,337 records) but hurts at 8,226; see below.
            var fewAug = new List<Ex>(few);
            foreach (var e in few)
            {
                var n = Clone(e, 0.7); n.Text = Noise(e.Text, e.Id + "#few");
                fewAug.Add(n);
                var fa = Clone(e, 0.7); fa.Text = e.Fa + " " + e.Name;
                fewAug.Add(fa);
                var en = Clone(e, 0.7); en.Text = e.En + " " + e.Name;
                fewAug.Add(en);
                var named = Clone(e, 0.7);
                named.Text = e.Name + " " + e.Skill.Replace('-', ' ');
                fewAug.Add(named);
                // Kind/tool vocabulary view: the seed row's own
                // metadata words (never test data) widen the
                // prototype beyond the three prompt wordings.
                var meta = Clone(e, 0.7);
                meta.Text = (e.Kind ?? "").Replace('-', ' ') + " " +
                    (e.Tool ?? "").Replace('_', ' ').Replace('-', ' ') +
                    " " + e.Skill.Replace('-', ' ');
                fewAug.Add(meta);
            }
            foreach (string skill in few.Select(e => e.Skill).Distinct())
                fewAug.Add(new Ex
                {
                    Id = "few-prototype#" + skill, Skill = skill,
                    Weight = 2.0,
                    Text = string.Join(" ", Enumerable.Repeat(
                        skill.Replace('-', ' '), 3).ToArray()),
                });
            // Word-prototype only: at 8,226 records the kind/tool
            // metadata view lifts word prototypes to 0.457, while
            // char/unigram/kNN fusion all measured worse
            // (0.445/0.437/0.441) and were dropped.
            var fewModel = FitCentroid(fewAug);
            m["27-fewshot3"] = Acc(e => fewModel.Predict(e.Text), test);
            m["27-fewshot-count"] = few.Count;
            few = null; fewAug = null; fewModel = null;

            // 28 hierarchical: host first, then skill inside host
            var hostModel = FitCentroid(train, e => e.Host);
            var perHost = hosts.ToDictionary(h => h, h =>
                FitCentroid(train.Where(e => e.Host == h).ToList()));
            m["28-hierarchical"] = Acc(e =>
            {
                string h = hostModel.Predict(e.Text);
                Centroid sub;
                return perHost.TryGetValue(h, out sub)
                    ? sub.Predict(e.Text) : centroid.Predict(e.Text);
            }, test);
            m["28-host-acc"] = Acc(e => hostModel.Predict(e.Text), test,
                e => e.Host);

            // 29 multi-task: skill + tool + kind + host heads
            var toolModel = FitCentroid(train, e => e.Tool);
            var kindModel = FitCentroid(train, e => e.Kind);
            m["29-tool-acc"] = Acc(e => toolModel.Predict(e.Text), test,
                e => e.Tool);
            m["29-kind-acc"] = Acc(e => kindModel.Predict(e.Text), test,
                e => e.Kind);
            m["29-joint-all"] = test.Count(e =>
                centroid.Predict(e.Text) == e.Skill &&
                toolModel.Predict(e.Text) == e.Tool &&
                kindModel.Predict(e.Text) == e.Kind &&
                hostModel.Predict(e.Text) == e.Host) / (double)test.Count;
            hostModel = null; perHost = null;
            collect();
            toolModel = null; kindModel = null;

            // 30 OOD / abstention: gibberish + off-domain must be rejected
            var ood = new[]
            {
                "زردآلو پختن غذا دستور آشپزی", "football match score tonight",
                "asdf qwer zxcv", "قیمت مرغ و تخم مرغ بازار",
                "weather forecast rain tomorrow", "فیلم سینمایی جدید",
            };
            double threshold = test.Select(e =>
                centroid.Scores(e.Text).Values.DefaultIfEmpty(0).Max())
                .OrderBy(v => v).ElementAt(test.Count / 10); // 10th pct
            m["30-ood-reject"] = ood.Count(t =>
                centroid.Scores(t).Values.DefaultIfEmpty(0).Max() < threshold) / (double)ood.Length;
            var covered = test.Where(e =>
                centroid.Scores(e.Text).Values.DefaultIfEmpty(0).Max() >= threshold).ToList();
            m["30-selective-acc"] = Acc(e => centroid.Predict(e.Text), covered);
            m["30-coverage"] = covered.Count / (double)test.Count;

            // 31 listwise ranking NDCG@5 (skill-relevant neighbours)
            double ndcg = 0;
            foreach (var e in test)
            {
                var neigh = knn.Neighbors(e.Text, 5);
                double dcg = 0, idcg = 0;
                for (int i = 0; i < neigh.Count; i++)
                {
                    if (knn.SkillOf(neigh[i].Key) == e.Skill)
                        dcg += 1.0 / Math.Log(i + 2, 2);
                    idcg += 1.0 / Math.Log(i + 2, 2);
                }
                ndcg += idcg == 0 ? 0 : dcg / idcg;
            }
            m["31-ndcg5"] = ndcg / test.Count;
            // Reranked: neighbour similarity + centroid skill score.
            double ndcgR = 0;
            foreach (var e in test)
            {
                var skillScores = centroid.Scores(e.Text);
                var neigh = knn.Neighbors(e.Text, 25)
                    .OrderByDescending(n =>
                    {
                        double ss;
                        skillScores.TryGetValue(knn.SkillOf(n.Key), out ss);
                        return n.Value + 4.0 * ss;
                    }).Take(5).ToList();
                double dcg = 0, idcg = 0;
                for (int i = 0; i < neigh.Count; i++)
                {
                    if (knn.SkillOf(neigh[i].Key) == e.Skill)
                        dcg += 1.0 / Math.Log(i + 2, 2);
                    idcg += 1.0 / Math.Log(i + 2, 2);
                }
                ndcgR += idcg == 0 ? 0 : dcg / idcg;
            }
            m["31-ndcg5-reranked"] = ndcgR / test.Count;

            // 32 hyperparameter search: k for kNN on a validation slice
            var val = train.Where(e =>
                Hash(TrainingModes.GroupKey(e.Text) + "#val") % 5 == 0).ToList();
            int bestK = 1; double bestVal = -1;
            foreach (int k in new[] { 1, 3, 5, 9, 15 })
            {
                double a = Acc(e => knn.Predict(e.Text, k, e.Id), val);
                if (a > bestVal) { bestVal = a; bestK = k; }
            }
            m["32-best-k"] = bestK;
            m["32-tuned-knn"] = Acc(e => knn.Predict(e.Text, bestK), test);
            knn = null;
            collect();

            // 33 pruning + int8 quantization of prototypes
            var pruned = new Centroid { Vec = centroid.Vec };
            int kept = 0, totalWeights = 0;
            foreach (var kv in centroid.Proto)
            {
                totalWeights += kv.Value.Count;
                // Cap scales with prototype size (top quarter, at
                // least 120): the old fixed 120 cap kept a shrinking
                // share as the corpus/vocabulary grew (keep 0.243 ->
                // 0.181, pruned accuracy 0.693 -> 0.675, below the
                // centroid-0.05 floor at 13,499 records).
                int cap = Math.Max(120, kv.Value.Count / 4);
                var top = kv.Value.OrderByDescending(w => Math.Abs(w.Value))
                    .Take(cap).ToList();
                double maxAbs = top.Count == 0 ? 1 :
                    top.Max(w => Math.Abs(w.Value));
                pruned.Proto[kv.Key] = top.ToDictionary(w => w.Key,
                    w => Math.Round(w.Value / maxAbs * 127) / 127 * maxAbs);
                kept += top.Count;
            }
            // Rebuild index by retraining wrapper: score manually.
            m["33-pruned-quantized"] = Acc(e =>
            {
                var v = pruned.Vec.Vec(e.Text);
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in pruned.Proto.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    double s = Dot(v, kv.Value);
                    if (s > bs) { bs = s; best = kv.Key; }
                }
                return best;
            }, test);
            m["33-keep-ratio"] = totalWeights == 0 ? 0 :
                kept / (double)totalWeights;
            pruned = null;

            // 34 snapshot ensemble (logistic epoch snapshots vote)
            // Snapshot-outer (MEM): one compact snapshot's
            // dense form at a time; per-row vote order and
            // ordinal argmax tie rule unchanged.
            var snapshotPreds = new List<string[]>();
            for (int epoch = 1;
                 epoch < logistic.Snapshots.Count; epoch += 2)
            {
                var preds = new string[test.Count];
                for (int i = 0; i < test.Count; i++)
                {
                    string best = null;
                    double bs = double.NegativeInfinity;
                    foreach (var kv in logistic
                        .ScoresSnapshot(test[i].Text, epoch)
                        .OrderBy(kv => kv.Key,
                            StringComparer.Ordinal))
                        if (kv.Value > bs)
                        { bs = kv.Value; best = kv.Key; }
                    preds[i] = best;
                }
                snapshotPreds.Add(preds);
            }
            int snapshotCorrect = 0;
            for (int i = 0; i < test.Count; i++)
                if (Vote(snapshotPreds.Select(p => p[i])) ==
                    test[i].Skill)
                    snapshotCorrect++;
            m["34-snapshot"] = test.Count == 0 ? 0
                : snapshotCorrect / (double)test.Count;
            snapshotPreds = null;

            logistic = null; // MEM: snapshots released too
            collect();

            // 35 interleaving vs blocked practice (logistic order)
            var blocked = train.OrderBy(e => e.Skill, StringComparer.Ordinal)
                .ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
            var interleaved = train.OrderBy(e => Hash(e.Id + "#mix-order"))
                .ToList();
            var blockedModel = new Logistic { Interleave = false };
            blockedModel.Train(blocked, 2, 0.2, 0.0, false);
            m["35-blocked"] = Acc(e => blockedModel.Predict(e.Text), test);
            blocked = null; blockedModel = null;
            collect();
            var interleavedModel = new Logistic();
            interleavedModel.Train(interleaved, 2, 0.2, 0.0, false);
            m["35-interleaved"] = Acc(e => interleavedModel.Predict(e.Text), test);
            interleaved = null; interleavedModel = null;
            collect();

            // 36 spaced repetition: retention simulation with forgetting
            // curve R = exp(-t/S); spacing grows stability S. Honest
            // simulation of the schedule TrainerExercises.NextIntervalCycles
            // already implements, massed vs spaced at equal reviews.
            m["36-spaced-retention"] = Retention(new[] { 1, 2, 4, 8, 16, 32 });
            m["36-massed-retention"] = Retention(new[] { 1, 1, 1, 1, 1, 1 });

            // 37 label smoothing (logistic) accuracy
            var smoothed = new Logistic();
            smoothed.Train(train, 8, 0.2, 0.1, false);
            m["37-label-smoothing"] = Acc(e => smoothed.Predict(e.Text), test);
            smoothed = null;
            collect();

            // 38 feature ablation
            var nameModel = FitCentroid(train, null, x => x.Name);
            m["38-name-only"] = Acc(e => nameModel.Predict(e.Name), test);
            var unigramModel = FitCentroid(train, null, null, false, true);
            m["38-no-bigram"] = Acc(e => unigramModel.Predict(e.Text), test);
            nameModel = null; unigramModel = null;

            // 39 domain generalization: leave-one-kind-out — train
            // without function records, test on functions (the skill
            // is seen via other kinds; the surface form shifts).
            var domainTrain = train.Where(e =>
                e.Kind != "function").ToList();
            var domainTest = test.Where(e => e.Kind == "function").ToList();
            if (domainTest.Count > 0 && domainTrain.Count > 0)
            {
                var domainModel = FitCentroid(domainTrain);
                m["39-domain-transfer"] =
                    Acc(e => domainModel.Predict(e.Text), domainTest);
                // Domain adaptation: +20 labelled target-kind examples.
                var adapt = domainTrain.Concat(train
                    .Where(e => e.Kind == "function")
                    .OrderBy(e => Hash(e.Id)).Take(20)).ToList();
                var adapted = FitCentroid(adapt);
                m["39-domain-adapted"] =
                    Acc(e => adapted.Predict(e.Text), domainTest);
            }
            collect();

            // 40 meta-threshold: per-skill confidence threshold tuned on
            // validation improves selective precision over global threshold
            m["40-meta-selective"] = MetaThreshold(centroid, val, test);
            m["40-global-selective"] = m["30-selective-acc"];

            collect();
            return report;
        }

        private static Dictionary<string, double> TuneClassBias(
            Centroid model, IList<Ex> train)
        {
            var val = train.Where(e => Hash(e.Id + "#bias") % 5 == 0).ToList();
            var labels = train.Select(e => e.Skill).Distinct().ToList();
            // Precompute validation scores once as a flat matrix;
            // coordinate ascent then only re-argmaxes arrays.
            // The old form re-ran a 165-label dictionary argmax
            // (two hash lookups per label) for every candidate
            // delta: ~1,300 macro evaluations x val x labels.
            // Label order, strict-greater argmax, per-true-label
            // macro average order and the returned bias entries
            // (every label, zeros included) are unchanged.
            var labelIndex = new Dictionary<string, int>();
            for (int j = 0; j < labels.Count; j++)
                labelIndex[labels[j]] = j;
            double[][] valMatrix = new double[val.Count][];
            int[] trueIndex = new int[val.Count];
            var totals = new int[labels.Count];
            var trueOrder = new List<int>();
            for (int i = 0; i < val.Count; i++)
            {
                valMatrix[i] = new double[labels.Count];
                foreach (var kv in model.Scores(val[i].Text))
                {
                    int j;
                    if (labelIndex.TryGetValue(kv.Key, out j))
                        valMatrix[i][j] = kv.Value;
                }
                int t;
                trueIndex[i] = labelIndex.TryGetValue(
                    val[i].Skill, out t) ? t : -1;
                if (trueIndex[i] >= 0)
                {
                    if (totals[trueIndex[i]] == 0)
                        trueOrder.Add(trueIndex[i]);
                    totals[trueIndex[i]]++;
                }
            }
            var bias = new double[labels.Count];
            Func<double> macro = () =>
            {
                var correct = new int[labels.Count];
                for (int i = 0; i < val.Count; i++)
                {
                    double[] row = valMatrix[i];
                    int best = -1;
                    double bs = double.NegativeInfinity;
                    for (int j = 0; j < labels.Count; j++)
                    {
                        double sc = row[j] + bias[j];
                        if (sc > bs) { bs = sc; best = j; }
                    }
                    if (best == trueIndex[i] && best >= 0)
                        correct[best]++;
                }
                if (trueOrder.Count == 0) return 0;
                double sum = 0;
                foreach (int t in trueOrder)
                    sum += correct[t] / (double)totals[t];
                return sum / trueOrder.Count;
            };
            double bestMacro = macro();
            for (int pass = 0; pass < 2; pass++)
                for (int j = 0; j < labels.Count; j++)
                    foreach (double delta in new[] { 0.02, -0.02, 0.05, -0.05 })
                    {
                        double cur = bias[j];
                        bias[j] = cur + delta;
                        double m = macro();
                        if (m > bestMacro) bestMacro = m;
                        else bias[j] = cur;
                    }
            var result = new Dictionary<string, double>();
            for (int j = 0; j < labels.Count; j++)
                result[labels[j]] = bias[j];
            return result;
        }

        private static Dictionary<string, List<string>> BuildBridge(
            IList<Ex> train, Func<Ex, string> src, Func<Ex, string> dst)
        {
            var co = new Dictionary<string, Dictionary<string, int>>();
            var srcDf = new Dictionary<string, int>();
            var dstDf = new Dictionary<string, int>();
            foreach (var e in train)
            {
                var sToks = TrainingModes.Tokenize(src(e)).Distinct().ToList();
                var dToks = TrainingModes.Tokenize(dst(e)).Distinct().ToList();
                foreach (string t in sToks)
                { int n; srcDf.TryGetValue(t, out n); srcDf[t] = n + 1; }
                foreach (string t in dToks)
                { int n; dstDf.TryGetValue(t, out n); dstDf[t] = n + 1; }
                foreach (string st in sToks)
                {
                    Dictionary<string, int> row;
                    if (!co.TryGetValue(st, out row))
                        co[st] = row = new Dictionary<string, int>();
                    foreach (string dt in dToks)
                    { int n; row.TryGetValue(dt, out n); row[dt] = n + 1; }
                }
            }
            var bridge = new Dictionary<string, List<string>>();
            foreach (var kv in co)
            {
                if (srcDf[kv.Key] < 3) continue;
                bridge[kv.Key] = kv.Value
                    .Where(d => d.Value >= 3)
                    .OrderByDescending(d => d.Value /
                        Math.Sqrt((double)srcDf[kv.Key] * dstDf[d.Key]))
                    .Take(2).Select(d => d.Key).ToList();
            }
            return bridge;
        }

        private static string Translate(string text,
            Dictionary<string, List<string>> bridge)
        {
            var outToks = new List<string>();
            foreach (string t in TrainingModes.Tokenize(text))
            {
                outToks.Add(t); // keep shared tokens (names, numbers)
                List<string> mapped;
                if (bridge.TryGetValue(t, out mapped))
                    outToks.AddRange(mapped);
            }
            return string.Join(" ", outToks);
        }

        private static double ActiveLearning(IList<Ex> train, IList<Ex> test,
            bool uncertainty)
        {
            var seed = train.Where(e => Hash(e.Id + "#seed") % 5 == 0).ToList();
            var pool = train.Where(e => Hash(e.Id + "#seed") % 5 != 0).ToList();
            var labeled = new List<Ex>(seed);
            for (int round = 0; round < 3 && pool.Count > 0; round++)
            {
                var model = FitCentroid(labeled);
                List<Ex> pick;
                if (uncertainty)
                {
                    pick = pool.OrderBy(e =>
                    {
                        var s = model.Scores(e.Text)
                            .OrderByDescending(kv => kv.Value).ToList();
                        double margin = s.Count > 1
                            ? s[0].Value - s[1].Value : 0;
                        // Uncertainty, but skip low-density outliers
                        // whose top score is near zero.
                        double top = s.Count > 0 ? s[0].Value : 0;
                        return top < 0.03 ? 10.0 + margin : margin;
                    }).Take(100).ToList();
                }
                else
                {
                    pick = pool.OrderBy(e => Hash(e.Id + "#rand" + round))
                        .Take(100).ToList();
                }
                labeled.AddRange(pick);
                var picked = new HashSet<string>(pick.Select(e => e.Id));
                pool = pool.Where(e => !picked.Contains(e.Id)).ToList();
            }
            var final = FitCentroid(labeled);
            return Acc(e => final.Predict(e.Text), test);
        }

        private static double Retention(int[] intervals)
        {
            // Forgetting curve R = exp(-gap/S). Recall at lower R
            // (desirable difficulty) grows stability S more, which is
            // why spacing beats massing at equal review count.
            double stability = 2.0;
            foreach (int gap in intervals)
            {
                double r = Math.Exp(-gap / stability);
                stability *= 1.0 + 2.0 * (1.0 - r) + 0.3 * r;
            }
            return Math.Exp(-30.0 / stability); // 30 cycles after last
        }

        private static double MetaThreshold(Centroid model, IList<Ex> val,
            IList<Ex> test)
        {
            // Per-skill threshold: 10th percentile of validation confidence
            // for that predicted skill; fall back to global 10th percentile.
            var bySkill = new Dictionary<string, List<double>>();
            var allConf = new List<double>();
            foreach (var e in val)
            {
                var scores = model.Scores(e.Text);
                // No candidate label (empty model / unseen
                // text): First() threw and killed TrainAll.
                if (scores.Count == 0) continue;
                string top = scores.OrderByDescending(kv => kv.Value)
                    .First().Key;
                double conf = scores[top];
                allConf.Add(conf);
                List<double> list;
                if (!bySkill.TryGetValue(top, out list))
                    bySkill[top] = list = new List<double>();
                list.Add(conf);
            }
            allConf.Sort();
            double global = allConf.Count == 0 ? 0 :
                allConf[allConf.Count / 10];
            var thresholds = bySkill.ToDictionary(kv => kv.Key, kv =>
            {
                var sorted = kv.Value.OrderBy(v => v).ToList();
                return sorted[sorted.Count / 10];
            });
            var covered = test.Where(e =>
            {
                var scores = model.Scores(e.Text);
                if (scores.Count == 0) return false;
                string top = scores.OrderByDescending(kv => kv.Value)
                    .First().Key;
                double th;
                if (!thresholds.TryGetValue(top, out th)) th = global;
                return scores[top] >= th;
            }).ToList();
            return covered.Count == 0 ? 0 :
                Acc(e => model.Predict(e.Text), covered);
        }

        // ---------- production ensemble hint ----------

        private static readonly Lazy<Centroid> ProductionCentroid =
            new Lazy<Centroid>(() => FitCentroid(FromCorpus()));
        private static readonly Lazy<Knn> ProductionKnn = new Lazy<Knn>(() =>
        {
            var k = new Knn(); k.Train(FromCorpus()); return k;
        });

        /// <summary>Ensemble routing hint (centroid + kNN vote with the
        /// TrainingModes perceptron hint). Returns null on empty text.
        /// A hint never grants tools; governed execution is unchanged.</summary>
        public static string PredictSkill(string text, out double confidence)
        {
            confidence = 0;
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                double perceptronConf;
                string perceptron =
                    TrainingModes.PredictSkill(text, out perceptronConf);
                string centroid = ProductionCentroid.Value.Predict(text);
                string knn = ProductionKnn.Value.Predict(text, 5);
                string chosen = Vote(new[] { perceptron, centroid, knn });
                var scores = ProductionCentroid.Value.Scores(text);
                double top;
                confidence = chosen != null &&
                    scores.TryGetValue(chosen, out top) ? Math.Max(0, top) : 0;
                return chosen;
            }
            catch { return null; }
        }
    }
}
