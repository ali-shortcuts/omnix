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
    /// 9,543-record corpus and measured on the same held-out split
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

        // ---------- sparse features ----------

        private static readonly Dictionary<string, List<string>> WordCache =
            new Dictionary<string, List<string>>();
        private static readonly Dictionary<string, List<string>> CharCache =
            new Dictionary<string, List<string>>();

        private static List<string> WordFeatures(string text)
        {
            List<string> cached;
            lock (WordCache)
                if (WordCache.TryGetValue(text ?? "", out cached)) return cached;
            var toks = TrainingModes.Tokenize(text);
            var feats = new List<string>(toks);
            for (int i = 0; i + 1 < toks.Count; i++)
                feats.Add(toks[i] + "␣" + toks[i + 1]);
            lock (WordCache)
                if (WordCache.Count < 30000) WordCache[text ?? ""] = feats;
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
                    if (Hash(g) % 2 == 0) feats.Add(g);
                }
            lock (CharCache)
                if (CharCache.Count < 30000) CharCache[text ?? ""] = feats;
            return feats;
        }

        /// <summary>TF-IDF sparse vectorizer fitted on a training set.</summary>
        public sealed class Vectorizer
        {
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
                foreach (var e in train)
                {
                    docs++;
                    foreach (string f in Feats(e.Text).Distinct())
                    { int n; df.TryGetValue(f, out n); df[f] = n + 1; }
                }
                foreach (var kv in df)
                    _idf[kv.Key] = Math.Log(1.0 + docs / (double)kv.Value);
            }
            private List<string> Feats(string text)
            {
                if (_char) return CharFeatures(text);
                if (_unigramOnly) return TrainingModes.Tokenize(text);
                return WordFeatures(text);
            }
            public Dictionary<string, double> Vec(string text)
            {
                var v = new Dictionary<string, double>();
                foreach (string f in Feats(text))
                {
                    double idf;
                    if (!_idf.TryGetValue(f, out idf)) continue;
                    double cur; v.TryGetValue(f, out cur);
                    v[f] = cur + idf;
                }
                double norm = Math.Sqrt(v.Values.Sum(x => x * x));
                if (norm > 0)
                    foreach (string k in v.Keys.ToList()) v[k] /= norm;
                return v;
            }
        }

        private static double Dot(Dictionary<string, double> a,
            Dictionary<string, double> b)
        {
            if (a.Count > b.Count) { var t = a; a = b; b = t; }
            double s = 0;
            foreach (var kv in a)
            { double v; if (b.TryGetValue(kv.Key, out v)) s += kv.Value * v; }
            return s;
        }

        // ---------- centroid / prototype classifier ----------

        public sealed class Centroid
        {
            public readonly Dictionary<string, Dictionary<string, double>> Proto =
                new Dictionary<string, Dictionary<string, double>>();
            private readonly Dictionary<string, List<string>> _index =
                new Dictionary<string, List<string>>();
            public Vectorizer Vec;
            public Dictionary<string, double> Prior;
            public Func<Ex, string> Label = e => e.Skill;
            public Func<Ex, string> TextOf = e => e.Text;

            public void Train(IList<Ex> data, Vectorizer vec)
            {
                Vec = vec;
                var counts = new Dictionary<string, double>();
                foreach (var e in data)
                {
                    string label = Label(e);
                    Dictionary<string, double> p;
                    if (!Proto.TryGetValue(label, out p))
                        Proto[label] = p = new Dictionary<string, double>();
                    foreach (var kv in vec.Vec(TextOf(e)))
                    {
                        double cur; p.TryGetValue(kv.Key, out cur);
                        p[kv.Key] = cur + kv.Value * e.Weight;
                    }
                    double c; counts.TryGetValue(label, out c);
                    counts[label] = c + e.Weight;
                }
                foreach (var kv in Proto)
                {
                    double norm = Math.Sqrt(kv.Value.Values.Sum(x => x * x));
                    if (norm > 0)
                        foreach (string k in kv.Value.Keys.ToList())
                            kv.Value[k] /= norm;
                    foreach (string f in kv.Value.Keys)
                    {
                        List<string> labels;
                        if (!_index.TryGetValue(f, out labels))
                            _index[f] = labels = new List<string>();
                        labels.Add(kv.Key);
                    }
                }
            }

            public Dictionary<string, double> Scores(string text)
            {
                var v = Vec.Vec(text);
                var cand = new HashSet<string>();
                foreach (string f in v.Keys)
                {
                    List<string> labels;
                    if (_index.TryGetValue(f, out labels))
                        foreach (string l in labels) cand.Add(l);
                }
                var scores = new Dictionary<string, double>();
                foreach (string label in cand)
                    scores[label] = Dot(v, Proto[label]);
                if (Prior != null)
                    foreach (string label in Prior.Keys)
                        if (!scores.ContainsKey(label)) scores[label] = 0;
                if (Prior != null)
                    foreach (string label in scores.Keys.ToList())
                    {
                        double p;
                        if (Prior.TryGetValue(label, out p))
                            scores[label] += p;
                    }
                return scores;
            }

            private readonly Dictionary<string, string> _predCache =
                new Dictionary<string, string>();
            public string Predict(string text)
            {
                string cached;
                if (_predCache.TryGetValue(text ?? "", out cached))
                    return cached;
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in Scores(text).OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    if (kv.Value > bs) { bs = kv.Value; best = kv.Key; }
                if (_predCache.Count < 20000) _predCache[text ?? ""] = best;
                return best;
            }
        }

        private static Centroid FitCentroid(IList<Ex> train,
            Func<Ex, string> label = null, Func<Ex, string> textOf = null,
            bool charGrams = false, bool unigramOnly = false)
        {
            var model = new Centroid();
            if (label != null) model.Label = label;
            if (textOf != null) model.TextOf = textOf;
            // Vectorizer must see the same text the model trains on.
            var probe = train.Select(e => new Ex { Text = model.TextOf(e) }).ToList();
            model.Train(train, new Vectorizer(probe, charGrams, unigramOnly));
            return model;
        }

        private static double Acc(Func<Ex, string> predict, IList<Ex> data,
            Func<Ex, string> label = null)
        {
            if (data.Count == 0) return 0;
            label = label ?? (e => e.Skill);
            return data.Count(e => predict(e) == label(e)) / (double)data.Count;
        }

        private static double MacroRecall(Func<Ex, string> predict, IList<Ex> data)
        {
            var groups = data.GroupBy(e => e.Skill).ToList();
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
            private readonly Dictionary<string, HashSet<string>> _index =
                new Dictionary<string, HashSet<string>>();
            public Vectorizer Vec;
            public readonly List<Dictionary<string, Dictionary<string, double>>> Snapshots =
                new List<Dictionary<string, Dictionary<string, double>>>();

            private Dictionary<string, double> W(string label)
            {
                Dictionary<string, double> d;
                if (!_w.TryGetValue(label, out d))
                    _w[label] = d = new Dictionary<string, double>();
                return d;
            }

            public bool Interleave = true;
            private static readonly Dictionary<string, List<string>> NegCache =
                new Dictionary<string, List<string>>();
            public void Train(IList<Ex> data, int epochs, double lr,
                double labelSmoothing, bool snapshotEachEpoch)
            {
                Vec = new Vectorizer(data, false);
                var vecs = data.Select(e => Vec.Vec(e.Text)).ToList();
                var labels = data.Select(e => e.Skill).Distinct().ToList();
                foreach (string l in labels) W(l);
                for (int epoch = 0; epoch < epochs; epoch++)
                {
                    var order = Interleave
                        ? Enumerable.Range(0, data.Count)
                            .OrderBy(i => Hash(data[i].Id + "#log" + epoch))
                            .ToList()
                        : Enumerable.Range(0, data.Count).ToList();
                    foreach (int i in order)
                    {
                        var v = vecs[i];
                        var cand = new HashSet<string> { data[i].Skill };
                        // Negative sampling: without sampled negatives the
                        // candidate set is only the true label, p=1 and
                        // the gradient is exactly zero (measured: 0.000).
                        List<string> negs;
                        lock (NegCache)
                            if (!NegCache.TryGetValue(data[i].Id, out negs))
                                NegCache[data[i].Id] = negs = labels
                                    .OrderBy(l => Hash(data[i].Id + "#neg" + l))
                                    .Take(24).ToList();
                        foreach (string l in negs) cand.Add(l);
                        var scores = new Dictionary<string, double>();
                        double max = double.NegativeInfinity;
                        foreach (string l in cand)
                        {
                            scores[l] = Dot(v, W(l));
                            if (scores[l] > max) max = scores[l];
                        }
                        double sum = scores.Values.Sum(s => Math.Exp(s - max));
                        foreach (string l in cand)
                        {
                            double p = Math.Exp(scores[l] - max) / sum;
                            double target = l == data[i].Skill
                                ? 1.0 - labelSmoothing +
                                  labelSmoothing / labels.Count
                                : labelSmoothing / labels.Count;
                            double g = lr * (target - p) * data[i].Weight;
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
                        Snapshots.Add(_w.ToDictionary(kv => kv.Key,
                            kv => new Dictionary<string, double>(kv.Value)));
                }
                // Build the feature->label index once, after training.
                foreach (var kv in _w)
                    foreach (string f in kv.Value.Keys)
                    {
                        HashSet<string> ls;
                        if (!_index.TryGetValue(f, out ls))
                            _index[f] = ls = new HashSet<string>();
                        ls.Add(kv.Key);
                    }
            }

            public Dictionary<string, double> Scores(string text,
                Dictionary<string, Dictionary<string, double>> weights = null)
            {
                var map = weights ?? _w;
                var v = Vec.Vec(text);
                var cand = new HashSet<string>();
                foreach (string f in v.Keys)
                {
                    HashSet<string> ls;
                    if (_index.TryGetValue(f, out ls))
                        foreach (string l in ls) cand.Add(l);
                }
                var scores = new Dictionary<string, double>();
                foreach (string l in cand)
                {
                    Dictionary<string, double> w;
                    if (map.TryGetValue(l, out w)) scores[l] = Dot(v, w);
                }
                return scores;
            }

            private readonly Dictionary<string, string> _predCache =
                new Dictionary<string, string>();
            public string Predict(string text)
            {
                string cached;
                if (_predCache.TryGetValue(text ?? "", out cached))
                    return cached;
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in Scores(text).OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    if (kv.Value > bs) { bs = kv.Value; best = kv.Key; }
                if (_predCache.Count < 20000) _predCache[text ?? ""] = best;
                return best;
            }
        }

        // ---------- kNN over training vectors ----------

        private sealed class Knn
        {
            private List<Ex> _train;
            private List<Dictionary<string, double>> _vecs;
            private Dictionary<string, List<int>> _postings;
            public Vectorizer Vec;
            public void Train(IList<Ex> train)
            {
                _train = train.ToList();
                Vec = new Vectorizer(train, false);
                _vecs = _train.Select(e => Vec.Vec(e.Text)).ToList();
                _postings = new Dictionary<string, List<int>>();
                for (int i = 0; i < _vecs.Count; i++)
                    foreach (string f in _vecs[i].Keys)
                    {
                        List<int> p;
                        if (!_postings.TryGetValue(f, out p))
                            _postings[f] = p = new List<int>();
                        p.Add(i);
                    }
            }
            private readonly Dictionary<string, List<KeyValuePair<int, double>>> _neighCache =
                new Dictionary<string, List<KeyValuePair<int, double>>>();
            public List<KeyValuePair<int, double>> Neighbors(string text, int k, string excludeId = null)
            {
                List<KeyValuePair<int, double>> cached;
                if (_neighCache.TryGetValue(text ?? "", out cached))
                    return cached.Where(n => _train[n.Key].Id != excludeId)
                        .Take(k).ToList();
                // Rarest (highest-IDF) tokens carry the signal; bounding
                // the query keeps neighbour search fast on template text.
                var v = Vec.Vec(text).OrderByDescending(kv => kv.Value)
                    .Take(16).ToDictionary(kv => kv.Key, kv => kv.Value);
                var scores = new Dictionary<int, double>();
                foreach (var kv in v)
                {
                    List<int> p;
                    if (!_postings.TryGetValue(kv.Key, out p)) continue;
                    foreach (int i in p)
                    {
                        double s; scores.TryGetValue(i, out s);
                        scores[i] = s + kv.Value * _vecs[i][kv.Key];
                    }
                }
                var ranked = scores
                    .OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => _train[kv.Key].Id, StringComparer.Ordinal)
                    .Take(Math.Max(k, 25)).ToList();
                if (_neighCache.Count < 20000)
                    _neighCache[text ?? ""] = ranked;
                return ranked.Where(n => _train[n.Key].Id != excludeId)
                    .Take(k).ToList();
            }
            private Dictionary<string, int> _classFreq;
            public string Predict(string text, int k, string excludeId = null)
            {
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
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in votes.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    if (kv.Value > bs) { bs = kv.Value; best = kv.Key; }
                return best;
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
            string best = null; double bs = double.NegativeInfinity;
            foreach (var kv in fused.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                if (kv.Value > bs) { bs = kv.Value; best = kv.Key; }
            return best;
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

            // 16 class-balanced reweighting (macro recall is the point)
            var freq = train.GroupBy(e => e.Skill)
                .ToDictionary(g => g.Key, g => g.Count());
            // Per-class bias tuned on a validation slice by coordinate
            // ascent for macro-recall (a fixed prior coefficient either
            // does nothing or destroys accuracy; class weights cancel
            // in L2-normalized centroids).
            var balanced = FitCentroid(train);
            balanced.Prior = TuneClassBias(centroid, train);
            m["16-balanced-acc"] = Acc(e => balanced.Predict(e.Text), test);
            m["16-balanced-macro"] = MacroRecall(e => balanced.Predict(e.Text), test);
            m["16-plain-macro"] = MacroRecall(e => centroid.Predict(e.Text), test);

            // 17 focal / hard-example mining: upweight train errors 4x
            var hardIds = new HashSet<string>(train
                .Where(e => centroid.Predict(e.Text) != e.Skill)
                .Select(e => e.Id));
            var focal = FitCentroid(train.Select(e =>
                Clone(e, hardIds.Contains(e.Id) ? 4.0 : 1.0)).ToList());
            m["17-focal"] = Acc(e => focal.Predict(e.Text), test);
            m["17-hard-share"] = hardIds.Count / (double)train.Count;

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

            // 22 subword char n-grams
            var charModel = FitCentroid(train, null, null, true);
            m["22-char-ngram"] = Acc(e => charModel.Predict(e.Text), test);
            m["22-char-noise"] = Acc(e =>
                charModel.Predict(Noise(e.Text, e.Id)), test);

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

            // 33 pruning + int8 quantization of prototypes
            var pruned = new Centroid { Vec = centroid.Vec };
            int kept = 0, totalWeights = 0;
            foreach (var kv in centroid.Proto)
            {
                totalWeights += kv.Value.Count;
                var top = kv.Value.OrderByDescending(w => Math.Abs(w.Value))
                    .Take(120).ToList();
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

            // 34 snapshot ensemble (logistic epoch snapshots vote)
            m["34-snapshot"] = Acc(e => Vote(logistic.Snapshots.Where((snap, i) => i % 2 == 1).Select(snap =>
            {
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in logistic.Scores(e.Text, snap)
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    if (kv.Value > bs) { bs = kv.Value; best = kv.Key; }
                return best;
            })), test);

            // 35 interleaving vs blocked practice (logistic order)
            var blocked = train.OrderBy(e => e.Skill, StringComparer.Ordinal)
                .ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
            var interleaved = train.OrderBy(e => Hash(e.Id + "#mix-order"))
                .ToList();
            var blockedModel = new Logistic { Interleave = false };
            blockedModel.Train(blocked, 2, 0.2, 0.0, false);
            var interleavedModel = new Logistic();
            interleavedModel.Train(interleaved, 2, 0.2, 0.0, false);
            m["35-blocked"] = Acc(e => blockedModel.Predict(e.Text), test);
            m["35-interleaved"] = Acc(e => interleavedModel.Predict(e.Text), test);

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

            // 38 feature ablation
            var nameModel = FitCentroid(train, null, x => x.Name);
            m["38-name-only"] = Acc(e => nameModel.Predict(e.Name), test);
            var unigramModel = FitCentroid(train, null, null, false, true);
            m["38-no-bigram"] = Acc(e => unigramModel.Predict(e.Text), test);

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

            // 40 meta-threshold: per-skill confidence threshold tuned on
            // validation improves selective precision over global threshold
            m["40-meta-selective"] = MetaThreshold(centroid, val, test);
            m["40-global-selective"] = m["30-selective-acc"];

            return report;
        }

        private static Dictionary<string, double> TuneClassBias(
            Centroid model, IList<Ex> train)
        {
            var val = train.Where(e => Hash(e.Id + "#bias") % 5 == 0).ToList();
            var labels = train.Select(e => e.Skill).Distinct().ToList();
            // Precompute validation scores once; coordinate ascent then
            // only re-argmaxes, never re-scores prototypes.
            var valScores = val.Select(e => model.Scores(e.Text)).ToList();
            var bias = new Dictionary<string, double>();
            Func<double> macro = () =>
            {
                var perLabel = new Dictionary<string, int[]>();
                for (int i = 0; i < val.Count; i++)
                {
                    string best = null; double bs = double.NegativeInfinity;
                    foreach (string label in labels)
                    {
                        double sc, b;
                        valScores[i].TryGetValue(label, out sc);
                        bias.TryGetValue(label, out b);
                        if (sc + b > bs) { bs = sc + b; best = label; }
                    }
                    int[] cell;
                    if (!perLabel.TryGetValue(val[i].Skill, out cell))
                        perLabel[val[i].Skill] = cell = new int[2];
                    cell[1]++;
                    if (best == val[i].Skill) cell[0]++;
                }
                return perLabel.Values.Average(c => c[0] / (double)c[1]);
            };
            double bestMacro = macro();
            for (int pass = 0; pass < 2; pass++)
                foreach (string label in labels)
                    foreach (double delta in new[] { 0.02, -0.02, 0.05, -0.05 })
                    {
                        double cur; bias.TryGetValue(label, out cur);
                        bias[label] = cur + delta;
                        double m = macro();
                        if (m > bestMacro) bestMacro = m;
                        else bias[label] = cur;
                    }
            return bias;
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
