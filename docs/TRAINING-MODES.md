# Training modes — OMNIX trains itself

OMNIX's own parameters are trained on the bundled 21,022-record corpus
(existing 1,852 + template catalogue 1,464 + dedicated collector
17,706, embedded and searchable);
the external model is never retrained. Forty parametric modes plus
43 trainer exercise modes (900,894 exercises). The measurements below
are the historical snapshot taken on the earlier 4,072-record corpus
(deterministic held-out split: 3,264 train / 808 test, 165 skill
labels) unless the mode defines its own protocol; they have not been
re-measured on the current corpus. IDF-weighted fa/en features with
Arabic-script folding (ي/ك/ZWNJ/digits). Training data is labels/counts
only — never document values, names, amounts, or API keys. A trained
hint never grants tools; governed execution is unchanged.

## Modes 1-9 (`TrainingModes.cs`)

| # | Mode | Measured on 4,072 records (historical snapshot) |
|---|------|---------------------------|
| 1 | Supervised (multinomial Naive Bayes) | 72.3% held-out accuracy |
| 2 | Contrastive margin perceptron (interleaved epochs) | 81.6% |
| 3 | Curriculum easy-to-hard | 81.4% (shuffled 81.6%) |
| 4 | Augmentation fa/en paraphrases (+10,161) | +1.4% on held-out paraphrases |
| 5 | Retrieval ranking TF-IDF | MRR 0.996, recall@1 99.3%, recall@5 100% |
| 6 | Reward/outcome EMA + UCB | 81.6% selection after outcome stream |
| 7 | Error-driven boosting | paraphrase gain +0.6% |
| 8 | Compositional unseen pairs (segment decoding, realistic pairs) | 81.9% per-intent top-2, 89.7% both top-5 |
| 9 | Calibration Platt margin scaling (validation-fitted) | ECE 0.183 → 0.035 |

Interleaving note: corpus order is grouped by kind/skill; blocked
perceptron training measured 64.5% vs 81.6% interleaved, so every
epoch is deterministically shuffled (mode 35 integrated into
production training).

## Modes 10-40 (`TrainingModesMax.cs`)

| # | Mode | Measured |
|---|------|----------|
| 10 | Centroid prototype | 76.2% |
| 11 | kNN retrieval classifier (k=5) | 59.8% |
| 12 | Logistic softmax + negative sampling | 79.1% |
| 13 | Ensemble voting (centroid+kNN+logistic) | 80.6% |
| 14 | Bagging (5 bootstrap centroids) | 76.4% |
| 15 | Cross-validation 5-fold | 73.4% ± 2.5% |
| 16 | Class-balanced per-class bias (validation-tuned) | 78.5% acc, macro-recall 32.7% (plain 30.7%) |
| 17 | Focal hard-example mining | 77.0% (hard share 15.3%) |
| 18 | Active learning (uncertainty) | 76.7% vs random 74.1% same budget |
| 19 | Semi-supervised self-training (anchored x5, strict, per-class cap) | 74.8% vs 76.1% seed (was 69.3%) |
| 20 | Cross-lingual fa/en (paired-view bridge + learned lexicon) | fa-only 66.3%, en-only 75.5%, fa→en 70.4%, en→fa 72.9% |
| 21 | Adversarial robustness | noise 65.6% → robust-trained 68.7% (clean 75.9%) |
| 22 | Subword char n-grams | 73.5%, noise 72.4% (most noise-robust) |
| 23 | Masked-token denoising | masked 73.1% → denoised 74.0% |
| 24 | Mixup | 76.6% |
| 25 | Distillation (ensemble teacher → student) | 74.5% from 30% seed |
| 26 | Continual/online host batches | final 76.2%, forgetting 1.4% |
| 27 | Few-shot prototypical (3/skill, augmented, word+char fusion) | 49.3% |
| 28 | Hierarchical host→skill | 76.7% (host alone 97.4%) |
| 29 | Multi-task heads | tool 91.0%, kind 78.0%, joint-all 64.7% |
| 30 | OOD abstention / selective | OOD reject 83.3%, selective 77.6% at 90.1% coverage |
| 31 | Listwise ranking NDCG@5 | 0.539 raw → 0.744 reranked |
| 32 | Hyperparameter search (kNN k) | best k=15, tuned 67.5% |
| 33 | Pruning + int8 quantization | 74.0% keeping 31.8% of weights |
| 34 | Snapshot ensemble | 78.1% |
| 35 | Interleaving vs blocked | 68.4% vs 67.0% (logistic, 2 epochs) |
| 36 | Spaced repetition (retention simulation) | spaced 78.2% vs massed 35.4% |
| 37 | Label smoothing | 79.3% |
| 38 | Feature ablation | no-bigram 71.0%, name-only 22.5% |
| 39 | Domain generalization/adaptation | leave-kind-out transfer 0.0% (honest), +20 target examples → 100% |
| 40 | Meta per-skill thresholds | selective 78.6% vs global 77.6% |

Production wiring: `search_office_reference` results are ranked
(mode 5) and carry a `trainedSkill=` hint from the model trained on
all data + augmentation (modes 2+3+4); `TrainingModesMax.PredictSkill`
adds the centroid+kNN+perceptron ensemble vote.
`TrainingModes.RecordOutcome(skill, success)` feeds mode 6 from real
run outcomes.

## Trainer exercise modes (`TrainerExercises.cs`)

43 exercise modes over all 21,022 records — 900,894 deterministic
exercises, curriculum-ordered, 5 folds, error weighting, spaced
repetition and reward/UCB mode selection: recall, reverse,
hard-negative, host-routing, version-gate, safety, composition,
cloze, typo-robust, cross-lingual (one language only — both
together leaked the answer), paraphrase, contrast-pair,
plan-sequence, abstain-ood, confidence-calibration,
multi-intent-split, tool-choice, error-recovery,
rare-skill-routing, numeric-calibration, agent-mode, exact-context, full-excel-access. Hard negatives now
come from the same skill (truly confusable), not random peers.

Not yet proven: real Excel/Word/PowerPoint behaviour (issue #53);
the measurements above predate the current corpus and are kept as a
labelled historical snapshot, not current-corpus results.
