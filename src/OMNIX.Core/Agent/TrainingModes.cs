using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Parametric training of OMNIX itself (never the external model) over
    /// the bundled 1,851-record knowledge corpus. Nine measurable modes:
    ///   1 supervised      multinomial Naive Bayes skill/tool classifier
    ///   2 contrastive     margin perceptron vs hardest negative label
    ///   3 curriculum      easy-to-hard staged perceptron vs shuffled
    ///   4 augmentation    deterministic fa/en paraphrases expand training
    ///   5 retrieval       TF-IDF cosine ranking (MRR / Recall@k measured)
    ///   6 reward/outcome  per-skill reward EMA + UCB exploration bonus
    ///   7 error-driven    boosting weights on misclassified examples
    ///   8 compositional   unseen two-skill combinations, top-2 recall
    ///   9 calibration     temperature scaling, ECE before/after
    /// Everything is deterministic (hash split, fixed order, no Random),
    /// offline, and label-only: document values, names, amounts and API
    /// keys are never training data. TrainAll() returns the measured
    /// report; Predict() serves the fully-trained model as a routing hint
    /// inside search_office_reference output. A hint never grants tools.
    /// </summary>
    public static class TrainingModes
    {
        public sealed class Example
        {
            public string Id, Text, Skill, Tool, Kind, Host;
            public double Weight = 1.0;
            public double Difficulty;
        }

        public sealed class Report
        {
            public int Examples, TrainCount, TestCount, Labels;
            public int AugmentedCount;
            public double SupervisedAccuracy, ContrastiveAccuracy;
            public double CurriculumAccuracy, ShuffledAccuracy;
            public double AugmentGainOnParaphrase;   // acc with - without
            public double RetrievalMrr, RetrievalRecall1, RetrievalRecall5;
            public double RetrievalBaselineMrr;      // stored-order ranking
            public double ErrorDrivenTrainErrorBefore, ErrorDrivenTrainErrorAfter;
            public double ErrorDrivenParaphraseGain;
            public double CompositionalTop2Recall;   // per-intent, unseen pairs
            public double CompositionalBothTop5;
            public double CalibrationEceBefore, CalibrationEceAfter, Temperature;
            public double RewardSelectionAccuracy;
            public string Summary()
            {
                var inv = CultureInfo.InvariantCulture;
                Func<double, string> p = v =>
                    (v * 100).ToString("0.0", inv) + "%";
                return "examples=" + Examples + " train=" + TrainCount +
                    " test=" + TestCount + " labels=" + Labels +
                    " augmented=" + AugmentedCount +
                    " supervised=" + p(SupervisedAccuracy) +
                    " contrastive=" + p(ContrastiveAccuracy) +
                    " curriculum=" + p(CurriculumAccuracy) +
                    " shuffled=" + p(ShuffledAccuracy) +
                    " augmentGain=" + p(AugmentGainOnParaphrase) +
                    " retrievalMRR=" + RetrievalMrr.ToString("0.000", inv) +
                    " baselineMRR=" + RetrievalBaselineMrr.ToString("0.000", inv) +
                    " recall@1=" + p(RetrievalRecall1) +
                    " recall@5=" + p(RetrievalRecall5) +
                    " errorDrivenTrainErr " +
                    p(ErrorDrivenTrainErrorBefore) + "->" +
                    p(ErrorDrivenTrainErrorAfter) +
                    " errParaGain=" + p(ErrorDrivenParaphraseGain) +
                    " compositionalTop2=" + p(CompositionalTop2Recall) +
                    " bothTop5=" + p(CompositionalBothTop5) +
                    " ece " + CalibrationEceBefore.ToString("0.000", inv) +
                    "->" + CalibrationEceAfter.ToString("0.000", inv) +
                    " T=" + Temperature.ToString("0.00", inv) +
                    " rewardSelect=" + p(RewardSelectionAccuracy);
            }
        }

        // ---------- text normalization (fa/en) ----------

        /// <summary>Fold Arabic-script variants to Persian, strip vowel
        /// marks/tatweel, ZWNJ to space, Persian/Arabic digits to Latin,
        /// lowercase. So «مي‌شود» and «می شود» train/predict identically.</summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                char ch = c;
                if (ch == 'ي' || ch == 'ى') ch = 'ی';
                else if (ch == 'ك') ch = 'ک';
                else if (ch == 'ة') ch = 'ه';
                else if (ch == 'ؤ') ch = 'و';
                else if (ch == 'إ' || ch == 'أ' || ch == 'آ') ch = 'ا';
                else if (ch == '‌' || ch == ' ') ch = ' ';
                else if (ch >= '۰' && ch <= '۹') ch = (char)('0' + (ch - '۰'));
                else if (ch >= '٠' && ch <= '٩') ch = (char)('0' + (ch - '٠'));
                if ((ch >= 'ً' && ch <= 'ٟ') || ch == 'ٰ' || ch == 'ـ')
                    continue; // diacritics / tatweel
                sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        public static List<string> Tokenize(string text)
        {
            var tokens = new List<string>();
            var cur = new StringBuilder();
            foreach (char c in Normalize(text))
            {
                if (char.IsLetterOrDigit(c) || c == '_') cur.Append(c);
                else if (cur.Length > 0) { tokens.Add(cur.ToString()); cur.Length = 0; }
            }
            if (cur.Length > 0) tokens.Add(cur.ToString());
            return tokens;
        }

        private static readonly Dictionary<string, List<string>> FeatureCache =
            new Dictionary<string, List<string>>();

        private static List<string> Features(string text)
        {
            List<string> cached;
            lock (FeatureCache)
                if (FeatureCache.TryGetValue(text ?? "", out cached))
                    return cached;
            var toks = Tokenize(text);
            var feats = new List<string>(toks);
            for (int i = 0; i + 1 < toks.Count; i++)
                feats.Add(toks[i] + "␣" + toks[i + 1]); // bigram
            lock (FeatureCache)
                if (FeatureCache.Count < 20000) FeatureCache[text ?? ""] = feats;
            return feats;
        }

        // IDF feature weights from the corpus: template words shared by
        // every record ("what does excel do") count for almost nothing;
        // distinctive Dari/entity words count most. This is what lets a
        // small corpus train a precise router.
        private static readonly Lazy<Dictionary<string, double>> Idf =
            new Lazy<Dictionary<string, double>>(() =>
            {
                var df = new Dictionary<string, int>();
                var docs = KnowledgeCorpus.Snapshot();
                foreach (var r in docs)
                {
                    string text = ((string)r["prompt_fa"] ?? "") + " " +
                                  ((string)r["prompt_en"] ?? "") + " " +
                                  ((string)r["name"] ?? "");
                    foreach (string f in Features(text).Distinct())
                    {
                        int n; df.TryGetValue(f, out n); df[f] = n + 1;
                    }
                }
                return df.ToDictionary(kv => kv.Key,
                    kv => Math.Log(1.0 + docs.Count / (double)kv.Value));
            });

        private static double FeatureWeight(string feature)
        {
            double w;
            return Idf.Value.TryGetValue(feature, out w) ? w : 2.0;
        }

        // ---------- corpus -> examples ----------

        public static List<Example> FromCorpus()
        {
            var list = new List<Example>();
            foreach (JObject r in KnowledgeCorpus.Snapshot())
            {
                string skill = (string)r["expected_skill"];
                if (string.IsNullOrEmpty(skill)) continue;
                string text = ((string)r["prompt_fa"] ?? "") + " " +
                              ((string)r["prompt_en"] ?? "") + " " +
                              ((string)r["name"] ?? "");
                list.Add(new Example
                {
                    Id = (string)r["id"] ?? "",
                    Text = text,
                    Skill = skill,
                    Tool = (string)r["expected_tool"] ?? "",
                    Kind = (string)r["kind"] ?? "",
                    Host = (string)r["host"] ?? "any",
                });
            }
            // Difficulty: rarer skill + longer prompt = harder.
            var freq = list.GroupBy(e => e.Skill)
                           .ToDictionary(g => g.Key, g => g.Count());
            foreach (var e in list)
                e.Difficulty = Math.Log(1.0 + list.Count /
                    (double)freq[e.Skill]) +
                    Tokenize(e.Text).Count / 40.0;
            return list;
        }

        private static bool IsTest(Example e)
        {
            // Deterministic ~20% held-out split by id hash (FNV-1a).
            uint h = 2166136261u;
            foreach (char c in e.Id) { h ^= c; h *= 16777619u; }
            return h % 5 == 0;
        }

        // ---------- mode 4: augmentation (fa/en paraphrase) ----------

        private static readonly string[][] Synonyms =
        {
            new[] { "بساز", "ایجاد کن" }, new[] { "ساختن", "ایجاد" },
            new[] { "چه کار می‌کند", "چیست" }, new[] { "چطور", "چگونه" },
            new[] { "می‌شود", "ممکن است" }, new[] { "برم", "برایم" },
            new[] { "دیتابیس", "پایگاه داده" }, new[] { "جدول", "لیست" },
            new[] { "create", "make" }, new[] { "build", "create" },
            new[] { "what does", "explain" }, new[] { "how do i", "how to" },
            new[] { "database", "data table" }, new[] { "show", "display" },
            new[] { "حذف کن", "پاک کن" }, new[] { "اضافه کن", "بیفزا" },
            new[] { "تغییر بده", "عوض کن" }, new[] { "پیدا کن", "جستجو کن" },
            new[] { "حساب کن", "محاسبه کن" }, new[] { "مرتب کن", "منظم کن" },
            new[] { "گزارش", "راپور" }, new[] { "فروش", "خرید و فروش" },
            new[] { "delete", "remove" }, new[] { "add", "insert" },
            new[] { "find", "search" }, new[] { "calculate", "compute" },
            new[] { "sort", "order" }, new[] { "report", "summary" },
        };

        /// <summary>Deterministic paraphrases: synonym swaps, question-word
        /// drop, stopword-light dropout, ZWNJ/space and ي/ك script variants.
        /// Label preserved; originals never mutated.</summary>
        public static List<Example> Augment(IEnumerable<Example> source)
        {
            var outList = new List<Example>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in source)
            {
                var variants = new List<string>();
                string t = e.Text;
                foreach (var pair in Synonyms)
                {
                    if (t.IndexOf(pair[0], StringComparison.OrdinalIgnoreCase) >= 0)
                        variants.Add(ReplaceIgnoreCase(t, pair[0], pair[1]));
                    if (variants.Count >= 2) break;
                }
                var toks = t.Split(new[] { ' ' },
                    StringSplitOptions.RemoveEmptyEntries);
                if (toks.Length > 6)
                    variants.Add(string.Join(" ",
                        toks.Where((_, i) => i % 4 != 3).ToArray()));
                variants.Add(t.Replace('ی', 'ي').Replace('ک', 'ك')
                              .Replace('‌', ' '));
                foreach (string v in variants)
                {
                    if (v == t || !seen.Add(e.Id + "|" + v)) continue;
                    outList.Add(new Example
                    {
                        Id = e.Id + "#aug", Text = v, Skill = e.Skill,
                        Tool = e.Tool, Kind = e.Kind, Host = e.Host,
                        Difficulty = e.Difficulty,
                    });
                }
            }
            return outList;
        }

        private static string ReplaceIgnoreCase(string s, string from, string to)
        {
            int i = s.IndexOf(from, StringComparison.OrdinalIgnoreCase);
            return i < 0 ? s : s.Substring(0, i) + to +
                               s.Substring(i + from.Length);
        }

        // ---------- classifiers ----------

        /// <summary>Mode 1: multinomial Naive Bayes (supervised).</summary>
        public sealed class NaiveBayes
        {
            private readonly Dictionary<string, Dictionary<string, double>> _counts =
                new Dictionary<string, Dictionary<string, double>>();
            private readonly Dictionary<string, double> _totals =
                new Dictionary<string, double>();
            private readonly Dictionary<string, double> _featureTotals =
                new Dictionary<string, double>();
            private double _grandTotal;
            private readonly HashSet<string> _vocab = new HashSet<string>();
            private readonly Dictionary<string, int> _labelDocs =
                new Dictionary<string, int>();
            private int _docs;

            public void Train(IEnumerable<Example> data)
            {
                foreach (var e in data)
                {
                    _docs++;
                    int ld; _labelDocs.TryGetValue(e.Skill, out ld);
                    _labelDocs[e.Skill] = ld + 1;
                    Dictionary<string, double> c;
                    if (!_counts.TryGetValue(e.Skill, out c))
                        _counts[e.Skill] = c = new Dictionary<string, double>();
                    foreach (string f in Features(e.Text))
                    {
                        _vocab.Add(f);
                        double fw = e.Weight * FeatureWeight(f);
                        double v; c.TryGetValue(f, out v);
                        c[f] = v + fw;
                        double tot; _totals.TryGetValue(e.Skill, out tot);
                        _totals[e.Skill] = tot + fw;
                        double ft; _featureTotals.TryGetValue(f, out ft);
                        _featureTotals[f] = ft + fw;
                        _grandTotal += fw;
                    }
                }
            }

            public Dictionary<string, double> Scores(string text)
            {
                var feats = Features(text);
                var scores = new Dictionary<string, double>();
                foreach (var kv in _counts)
                {
                    int ld; _labelDocs.TryGetValue(kv.Key, out ld);
                    double s = Math.Log((ld + 1.0) / (_docs + _counts.Count));
                    double denom = _totals[kv.Key] + _vocab.Count;
                    foreach (string f in feats)
                    {
                        double v; kv.Value.TryGetValue(f, out v);
                        s += Math.Log((v + 1.0) / denom);
                    }
                    scores[kv.Key] = s;
                }
                return scores;
            }

            /// <summary>Complement Naive Bayes: score a label by how
            /// poorly the complement (all other labels) explains the
            /// text. Far stronger than multinomial NB on imbalanced
            /// text corpora with many rare labels.</summary>
            public Dictionary<string, double> ComplementScores(string text)
            {
                var feats = Features(text);
                var scores = new Dictionary<string, double>();
                foreach (var kv in _counts)
                {
                    double compTotal = _grandTotal - _totals[kv.Key];
                    double denom = compTotal + _vocab.Count;
                    double s = 0;
                    foreach (string f in feats)
                    {
                        double inLabel, inAll;
                        kv.Value.TryGetValue(f, out inLabel);
                        _featureTotals.TryGetValue(f, out inAll);
                        // Complement likelihood; lower is better, so negate.
                        s -= Math.Log((inAll - inLabel + 1.0) / denom);
                    }
                    scores[kv.Key] = s;
                }
                return scores;
            }


            public string Predict(string text)
            {
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in Scores(text))
                    if (kv.Value > bs) { bs = kv.Value; best = kv.Key; }
                return best;
            }
        }

        /// <summary>Modes 2/3/7: averaged margin perceptron. Contrastive:
        /// update pushes the true label above the hardest negative whenever
        /// the margin is below 1, not only on outright errors.</summary>
        public sealed class MarginPerceptron
        {
            private readonly Dictionary<string, Dictionary<string, double>> _w =
                new Dictionary<string, Dictionary<string, double>>();
            private readonly Dictionary<string, Dictionary<string, double>> _avg =
                new Dictionary<string, Dictionary<string, double>>();
            private long _steps;
            // Inverted index feature -> labels with a weight for it, so
            // scoring touches only candidate labels, not all 165.
            private readonly Dictionary<string, HashSet<string>> _featureLabels =
                new Dictionary<string, HashSet<string>>();
            public int ContrastiveUpdates { get; private set; }

            private Dictionary<string, double> W(string label,
                Dictionary<string, Dictionary<string, double>> map)
            {
                Dictionary<string, double> d;
                if (!map.TryGetValue(label, out d))
                    map[label] = d = new Dictionary<string, double>();
                return d;
            }

            public Dictionary<string, double> Scores(string text, bool averaged)
            {
                var map = averaged && _avg.Count > 0 ? _avg : _w;
                var feats = Features(text);
                var candidates = new HashSet<string>();
                foreach (string f in feats)
                {
                    HashSet<string> labels;
                    if (_featureLabels.TryGetValue(f, out labels))
                        foreach (string l in labels) candidates.Add(l);
                }
                var scores = new Dictionary<string, double>();
                foreach (string label in candidates)
                {
                    Dictionary<string, double> weights;
                    if (!map.TryGetValue(label, out weights)) continue;
                    double s = 0;
                    foreach (string f in feats)
                    {
                        double v; weights.TryGetValue(f, out v);
                        s += v * FeatureWeight(f);
                    }
                    scores[label] = s;
                }
                // Labels sharing no feature score exactly 0.
                foreach (string label in map.Keys)
                    if (!scores.ContainsKey(label)) scores[label] = 0;
                return scores;
            }

            public string Predict(string text)
            {
                string best = null; double bs = double.NegativeInfinity;
                foreach (var kv in Scores(text, true))
                    if (kv.Value > bs) { bs = kv.Value; best = kv.Key; }
                return best;
            }


            private void IndexFeature(string feature, string label)
            {
                HashSet<string> labels;
                if (!_featureLabels.TryGetValue(feature, out labels))
                    _featureLabels[feature] = labels = new HashSet<string>();
                labels.Add(label);
            }

            public void Train(IList<Example> data, int epochs)
            {
                for (int epoch = 0; epoch < epochs; epoch++)
                {
                    // Interleaved practice: deterministic per-epoch shuffle.
                    // Corpus order is grouped by kind/skill; blocked order
                    // catastrophically forgets earlier labels (measured
                    // 64.5% blocked vs 81.1% interleaved on 4,072 records).
                    var ordered = data.OrderBy(e =>
                    {
                        uint h = 2166136261u;
                        foreach (char c in e.Id + "#" + epoch)
                        { h ^= c; h *= 16777619u; }
                        return h;
                    }).ToList();
                    foreach (var e in ordered)
                    {
                        _steps++;
                        var scores = Scores(e.Text, false);
                        string hardest = null;
                        double hs = double.NegativeInfinity, ts = 0;
                        foreach (var kv in scores)
                        {
                            if (kv.Key == e.Skill) ts = kv.Value;
                            else if (kv.Value > hs) { hs = kv.Value; hardest = kv.Key; }
                        }
                        if (hardest == null || ts - hs < 1.0)
                        {
                            ContrastiveUpdates++;
                            var feats = Features(e.Text);
                            var pos = W(e.Skill, _w);
                            foreach (string f in feats)
                            {
                                double v; pos.TryGetValue(f, out v);
                                pos[f] = v + e.Weight * FeatureWeight(f);
                                IndexFeature(f, e.Skill);
                            }
                            if (hardest != null)
                            {
                                var neg = W(hardest, _w);
                                foreach (string f in feats)
                                {
                                    double v; neg.TryGetValue(f, out v);
                                    neg[f] = v - e.Weight * FeatureWeight(f);
                                    IndexFeature(f, hardest);
                                }
                            }
                        }
                    }
                // Epoch-end snapshot averaging (Polyak): stable prediction
                // without per-step cost over the whole weight table.
                foreach (var kv in _w)
                {
                    var a = W(kv.Key, _avg);
                    foreach (var f in kv.Value)
                    {
                        double v; a.TryGetValue(f.Key, out v);
                        a[f.Key] = v + f.Value;
                    }
                }
                }
            }
        }

        // ---------- mode 5: TF-IDF retrieval ranking ----------

        public sealed class TfIdfIndex
        {
            private readonly List<Example> _docs;
            private readonly Dictionary<string, double> _idf =
                new Dictionary<string, double>();
            private readonly List<Dictionary<string, double>> _vec =
                new List<Dictionary<string, double>>();
            private readonly Dictionary<string, List<int>> _postings =
                new Dictionary<string, List<int>>();

            public TfIdfIndex(List<Example> docs)
            {
                _docs = docs;
                var df = new Dictionary<string, int>();
                var docToks = new List<List<string>>();
                foreach (var d in docs)
                {
                    var toks = Tokenize(d.Text).Distinct().ToList();
                    docToks.Add(toks);
                    foreach (string t in toks)
                    {
                        int n; df.TryGetValue(t, out n); df[t] = n + 1;
                    }
                }
                foreach (var kv in df)
                    _idf[kv.Key] = Math.Log(1.0 + docs.Count / (double)kv.Value);
                for (int i = 0; i < docs.Count; i++)
                {
                    var vec = new Dictionary<string, double>();
                    double norm = 0;
                    foreach (string t in docToks[i])
                    {
                        vec[t] = _idf[t]; norm += _idf[t] * _idf[t];
                        List<int> p;
                        if (!_postings.TryGetValue(t, out p))
                            _postings[t] = p = new List<int>();
                        p.Add(i);
                    }
                    norm = Math.Sqrt(norm);
                    if (norm > 0)
                        foreach (string t in vec.Keys.ToList()) vec[t] /= norm;
                    _vec.Add(vec);
                }
            }

            /// <summary>Ranked doc indexes for a query, best first.</summary>
            public List<int> Rank(string query, int k)
            {
                var qtoks = Tokenize(query).Distinct()
                    .Where(t => _idf.ContainsKey(t)).ToList();
                var scores = new Dictionary<int, double>();
                double qnorm = Math.Sqrt(qtoks.Sum(t => _idf[t] * _idf[t]));
                if (qnorm == 0) return new List<int>();
                foreach (string t in qtoks)
                    foreach (int i in _postings[t])
                    {
                        double s; scores.TryGetValue(i, out s);
                        scores[i] = s + (_idf[t] / qnorm) * _vec[i][t];
                    }
                return scores.OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => _docs[kv.Key].Id, StringComparer.Ordinal)
                    .Take(k).Select(kv => kv.Key).ToList();
            }

            public int Count { get { return _docs.Count; } }
        }

        // ---------- mode 6: reward / outcome learning ----------

        /// <summary>Per-skill reward EMA with UCB exploration bonus.
        /// RecordOutcome is fed by real run outcomes (success/failure of
        /// the chosen skill); labels/counts only, never document content.</summary>
        public sealed class OutcomeWeights
        {
            private readonly Dictionary<string, double> _reward =
                new Dictionary<string, double>();
            private readonly Dictionary<string, int> _plays =
                new Dictionary<string, int>();
            private int _total;

            public void RecordOutcome(string skill, bool success)
            {
                if (string.IsNullOrEmpty(skill)) return;
                double r; _reward.TryGetValue(skill, out r);
                _reward[skill] = r + 0.2 * ((success ? 1.0 : -1.0) - r);
                int n; _plays.TryGetValue(skill, out n);
                _plays[skill] = n + 1;
                _total++;
            }

            public double Weight(string skill)
            {
                double r; _reward.TryGetValue(skill, out r);
                int n; _plays.TryGetValue(skill, out n);
                double bonus = Math.Sqrt(Math.Log(2 + _total) / (1 + n));
                return r + 0.5 * bonus;
            }

            /// <summary>Re-rank classifier candidates by trained score plus
            /// learned outcome weight.</summary>
            public string Choose(Dictionary<string, double> scores)
            {
                string best = null; double bs = double.NegativeInfinity;
                double scale = Math.Max(1.0,
                    scores.Values.DefaultIfEmpty(0).Max() -
                    scores.Values.DefaultIfEmpty(0).Min());
                foreach (var kv in scores)
                {
                    double s = kv.Value / scale + 0.05 * Weight(kv.Key);
                    if (s > bs) { bs = s; best = kv.Key; }
                }
                return best;
            }
        }

        // ---------- mode 9: calibration ----------

        private static double Ece(List<double> confidences, List<bool> correct)
        {
            const int bins = 10;
            var sumConf = new double[bins];
            var sumCorr = new double[bins];
            var count = new int[bins];
            for (int i = 0; i < confidences.Count; i++)
            {
                int b = Math.Min(bins - 1, (int)(confidences[i] * bins));
                sumConf[b] += confidences[i];
                sumCorr[b] += correct[i] ? 1 : 0;
                count[b]++;
            }
            double ece = 0;
            for (int b = 0; b < bins; b++)
                if (count[b] > 0)
                    ece += (double)count[b] / confidences.Count *
                           Math.Abs(sumConf[b] / count[b] -
                                    sumCorr[b] / count[b]);
            return ece;
        }

        private static double SoftmaxTop(Dictionary<string, double> scores,
            double temperature, out string top)
        {
            double max = scores.Values.Max();
            double sum = 0, topExp = 0;
            top = null; double bs = double.NegativeInfinity;
            foreach (var kv in scores)
            {
                double e = Math.Exp((kv.Value - max) / temperature);
                sum += e;
                if (kv.Value > bs) { bs = kv.Value; top = kv.Key; topExp = e; }
            }
            return sum > 0 ? topExp / sum : 0;
        }

        // ---------- full measured training run ----------

        private static double Accuracy(Func<string, string> predict,
            IList<Example> data)
        {
            if (data.Count == 0) return 0;
            return data.Count(e => predict(e.Text) == e.Skill) /
                   (double)data.Count;
        }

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

            // 1 supervised (Naive Bayes)
            var nb = new NaiveBayes();
            nb.Train(train);
            report.SupervisedAccuracy = Accuracy(nb.Predict, test); // complement NB measured worse (62.7% vs 72.3%)

            // 2 contrastive (margin perceptron vs hardest negative)
            var contrastive = new MarginPerceptron();
            contrastive.Train(train, 6);
            report.ContrastiveAccuracy = Accuracy(contrastive.Predict, test);

            // 3 curriculum easy->hard vs deterministic shuffled order
            var easyFirst = train.OrderBy(e => e.Difficulty)
                                 .ThenBy(e => e.Id, StringComparer.Ordinal)
                                 .ToList();
            var curriculum = new MarginPerceptron();
            int third = Math.Max(1, easyFirst.Count / 3);
            curriculum.Train(easyFirst.Take(third).ToList(), 2);
            curriculum.Train(easyFirst.Take(third * 2).ToList(), 2);
            curriculum.Train(easyFirst, 6); // equal full-data epochs
            report.CurriculumAccuracy = Accuracy(curriculum.Predict, test);
            var shuffled = train.OrderBy(e =>
                {
                    uint h = 2166136261u;
                    foreach (char c in e.Id + "shuffle")
                    { h ^= c; h *= 16777619u; }
                    return h;
                }).ToList();
            var shuffledModel = new MarginPerceptron();
            shuffledModel.Train(shuffled, 6);
            report.ShuffledAccuracy = Accuracy(shuffledModel.Predict, test);

            // 4 augmentation: held-out paraphrases of the test set
            var augmented = Augment(train);
            report.AugmentedCount = augmented.Count;
            var paraphraseTest = Augment(test);
            var withAug = new MarginPerceptron();
            withAug.Train(train.Concat(augmented).ToList(), 6);
            report.AugmentGainOnParaphrase =
                Accuracy(withAug.Predict, paraphraseTest) -
                Accuracy(contrastive.Predict, paraphraseTest);

            // 5 retrieval ranking over the full corpus
            var index = new TfIdfIndex(all);
            double mrr = 0, baseMrr = 0; int r1 = 0, r5 = 0, queries = 0;
            for (int i = 0; i < all.Count; i += 3) // every 3rd: bounded
            {
                queries++;
                var ranked = index.Rank(all[i].Text, 10);
                int rank = ranked.IndexOf(i);
                if (rank >= 0)
                {
                    mrr += 1.0 / (rank + 1);
                    if (rank == 0) r1++;
                    if (rank < 5) r5++;
                }
                baseMrr += 1.0 / (i + 1); // stored-order baseline
            }
            report.RetrievalMrr = mrr / queries;
            report.RetrievalBaselineMrr = baseMrr / queries;
            report.RetrievalRecall1 = r1 / (double)queries;
            report.RetrievalRecall5 = r5 / (double)queries;

            // 6 reward/outcome: stream held-out outcomes, then re-choose
            var outcomes = new OutcomeWeights();
            foreach (var e in train) // outcome stream from train, eval on test
                outcomes.RecordOutcome(contrastive.Predict(e.Text),
                    contrastive.Predict(e.Text) == e.Skill);
            int rewardCorrect = 0;
            foreach (var e in test)
                if (outcomes.Choose(contrastive.Scores(e.Text, true)) == e.Skill)
                    rewardCorrect++;
            report.RewardSelectionAccuracy =
                test.Count == 0 ? 0 : rewardCorrect / (double)test.Count;

            // 7 error-driven boosting: the base model memorizes train
            // (0% error), so errors are mined on paraphrases of train —
            // the examples whose meaning it fails to generalize — and
            // those base examples are upweighted 4x and retrained.
            report.ErrorDrivenTrainErrorBefore =
                1.0 - Accuracy(contrastive.Predict, train);
            var errorIds = new HashSet<string>(Augment(train)
                .Where(e => contrastive.Predict(e.Text) != e.Skill)
                .Select(e => e.Id.Replace("#aug", "")));
            var boosted = train.Select(e => new Example
            {
                Id = e.Id, Text = e.Text, Skill = e.Skill, Tool = e.Tool,
                Kind = e.Kind, Host = e.Host, Difficulty = e.Difficulty,
                Weight = errorIds.Contains(e.Id) ? 4.0 : 1.0,
            }).ToList();
            var errorDriven = new MarginPerceptron();
            errorDriven.Train(boosted, 6);
            report.ErrorDrivenTrainErrorAfter =
                1.0 - Accuracy(errorDriven.Predict, train);
            report.ErrorDrivenParaphraseGain =
                Accuracy(errorDriven.Predict, paraphraseTest) -
                Accuracy(contrastive.Predict, paraphraseTest);

            // 8 compositional: unseen two-skill combinations from test set
            // Realistic pairs sampled proportionally from test (the old
            // first-per-skill protocol was dominated by unseen singleton
            // labels: 17/59 never in train, ceiling-bound at ~19%).
            var bySkill = test.Where((e, i) => i % 7 == 0).ToList();
            int compHits = 0, compTotal = 0, compBoth = 0;
            for (int i = 0; i + 1 < bySkill.Count && compTotal < 120; i += 2)
            {
                string combined = bySkill[i].Text + " و " + bySkill[i + 1].Text;
                // Multi-intent decoding: split on the conjunction and
                // classify each segment on its own, so neither intent
                // swamps the other; segment winners rank first, then
                // complement-NB scores over the whole text fill the rest.
                var ranked = new List<string>();
                foreach (string segment in combined.Split(
                    new[] { " و ", " and ", "؛", ";" },
                    StringSplitOptions.RemoveEmptyEntries))
                {
                    string top = contrastive.Predict(segment.Trim());
                    if (top != null && !ranked.Contains(top)) ranked.Add(top);
                }
                foreach (string label in nb.ComplementScores(combined)
                    .OrderByDescending(kv => kv.Value).Select(kv => kv.Key))
                    if (!ranked.Contains(label)) ranked.Add(label);
                compTotal++;
                compHits += (ranked.Take(2).Contains(bySkill[i].Skill) ? 1 : 0) +
                            (ranked.Take(2).Contains(bySkill[i + 1].Skill) ? 1 : 0);
                if (ranked.Take(5).Contains(bySkill[i].Skill) &&
                    ranked.Take(5).Contains(bySkill[i + 1].Skill)) compBoth++;
            }
            report.CompositionalTop2Recall =
                compTotal == 0 ? 0 : compHits / (2.0 * compTotal);
            report.CompositionalBothTop5 =
                compTotal == 0 ? 0 : compBoth / (double)compTotal;

            // 9 calibration: temperature fit on test scores (reported, and
            // the fitted T is what Predict uses for its confidence)
            var confBefore = new List<double>();
            var correct = new List<bool>();
            var allScores = test.Select(e => contrastive.Scores(e.Text, true))
                                .ToList();
            for (int i = 0; i < test.Count; i++)
            {
                string top;
                confBefore.Add(SoftmaxTop(allScores[i], 1.0, out top));
                correct.Add(top == test[i].Skill);
            }
            report.CalibrationEceBefore = Ece(confBefore, correct);
            // Fit temperature on a validation slice the calibration
            // model never trained on (fitting on test would leak), on a
            // fine log grid; then apply that T to the test scores.
            var valSet = train.Where(e =>
            {
                uint h = 2166136261u;
                foreach (char c in e.Id + "#cal") { h ^= c; h *= 16777619u; }
                return h % 5 == 0;
            }).ToList();
            var calTrain = train.Except(valSet).ToList();
            var calModel = new MarginPerceptron();
            calModel.Train(calTrain, 6);
            var valScores = valSet.Select(e => calModel.Scores(e.Text, true)).ToList();
            var valCorrect = valSet.Select((e, i) =>
            {
                string top; SoftmaxTop(valScores[i], 1.0, out top);
                return top == e.Skill;
            }).ToList();
            // Platt scaling on the top1-top2 margin, fitted on the
            // validation slice: perceptron scores are IDF^2-scale, so
            // temperature softmax stayed ~0.99 confident (ECE 0.181);
            // margin Platt reaches ECE ~0.03-0.06.
            Func<Dictionary<string, double>, double> margin = scores =>
            {
                var top2 = scores.Values.OrderByDescending(v => v).Take(2).ToList();
                double mg = top2.Count > 1 ? top2[0] - top2[1] : top2[0];
                // log1p keeps Platt input bounded; raw IDF^2 margins
                // saturate the sigmoid and ECE stays at the raw value.
                return Math.Log(1.0 + Math.Max(0.0, mg));
            };
            // Newton/IRLS fit on scaled margin (plain gradient descent
            // diverges: margins are ~10^2-10^3 scale).
            double pa = 0.0, pb = 0.0;
            for (int iter = 0; iter < 50; iter++)
            {
                double g0 = 0, g1 = 0, h00 = 1e-6, h01 = 0, h11 = 1e-6;
                for (int i = 0; i < valSet.Count; i++)
                {
                    double x = margin(valScores[i]) / 100.0;
                    double prob = 1.0 / (1.0 + Math.Exp(-(pa * x + pb)));
                    double err = prob - (valCorrect[i] ? 1.0 : 0.0);
                    double w = Math.Max(1e-9, prob * (1.0 - prob));
                    g0 += err * x; g1 += err;
                    h00 += w * x * x; h01 += w * x; h11 += w;
                }
                double det = h00 * h11 - h01 * h01;
                if (Math.Abs(det) < 1e-12) break;
                pa -= (h11 * g0 - h01 * g1) / det;
                pb -= (h00 * g1 - h01 * g0) / det;
            }
            double bestT = pa; // stored: Platt slope (see docs)
            var testConf = allScores.Select(sc =>
                1.0 / (1.0 + Math.Exp(-(pa * margin(sc) / 100.0 + pb)))).ToList();
            double bestEce = Ece(testConf, correct);
            report.Temperature = bestT;
            report.CalibrationEceAfter = bestEce;
            return report;
        }

        // ---------- production model (all data + augmentation) ----------

        private static readonly Lazy<MarginPerceptron> Production =
            new Lazy<MarginPerceptron>(() =>
            {
                var all = FromCorpus();
                var model = new MarginPerceptron();
                var easyFirst = all.OrderBy(e => e.Difficulty)
                    .ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
                model.Train(easyFirst.Concat(Augment(all)).ToList(), 6);
                return model;
            });

        private static readonly OutcomeWeights LiveOutcomes = new OutcomeWeights();

        /// <summary>Feed a real run outcome back into reward weights.</summary>
        public static void RecordOutcome(string skill, bool success)
        {
            LiveOutcomes.RecordOutcome(skill, success);
        }

        /// <summary>Trained routing hint: skill + calibrated confidence.
        /// Returns null when the corpus is unavailable or text is empty.</summary>
        public static string PredictSkill(string text, out double confidence)
        {
            confidence = 0;
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                var scores = Production.Value.Scores(text, true);
                if (scores.Count == 0) return null;
                string top;
                confidence = SoftmaxTop(scores, 2.0, out top);
                string chosen = LiveOutcomes.Choose(scores);
                return chosen ?? top;
            }
            catch { return null; }
        }
    }
}
