# Evaluation

Changes to VoiceCtrl's models, prompts and rules are measured before they ship. This page shows how, and the results behind the numbers in the [README](../README.md).

## Method

- **The app's own code is what gets tested.** The benchmarks in [`tools`](../tools) call the same classes the app runs, so a number here is a number the app produces.
- **Development sets and held-out sets are separate.** Changes are tuned on a development set, then checked on cases that weren't used for tuning.
- **Pass rules are code, not opinion.** A layout case passes when it has the target's words (one in twenty may differ, and punctuation never counts), its exact list items, and the right lines for the app.
- **Speed and quality are measured together.** A faster setup ships only if the same cases still pass.

**Test PC:** Ryzen 7 4800HS, 24 GB, processor only. The **4-core laptop profile** is that PC limited to 4 cores and 4 model threads.

**Models:** Parakeet Unified 0.6B (int8) for speech, Gemma 4 E2B (Q4_K_M) with its drafter for cleanup.

## Against other dictation apps

Our own test sets show whether a change helped. They can't show how VoiceCtrl compares with other apps, so 4.1 was also run on an independent benchmark: the [Voice Arena Dictation Bench](https://huggingface.co/datasets/VoiceArena/Dictation_Dataset), whose paper (version 2.1, 23 December 2026) scores 26 dictation tools on the Mac. The recordings are by Voice Arena, under CC BY-NC 4.0.

- **Ready to send** is the share of dictations that need no edit at all. The benchmark calls it ZER. Higher is better.
- **Needs fixing** is the share of characters an editor would have to change. The benchmark calls it AMEND. Lower is better.

| App | Ready to send | Needs fixing | Transcribes |
| --- | --- | --- | --- |
| Superwhisper S2 | 90.0% | 0.26% | Cloud |
| Earmark | 89.3% | 0.21% | Cloud |
| Function Voice 1 | 88.7% | 0.25% | Cloud |
| Granola | 88.7% | 0.54% | Cloud |
| SpeechifyAI Homer | 88.0% | 0.15% | Cloud |
| FluidVoice Early Access | 88.0% | 0.23% | Cloud |
| Wispr Flow (Canto-2) | 87.3% | 0.22% | Cloud |
| Typeless | 87.3% | 0.52% | Cloud |
| Claude Quick write | 85.3% | 0.42% | Cloud |
| Aqua Voice | 84.7% | 0.40% | Cloud |
| Blurt | 80.0% | 0.38% | Cloud |
| Willow Voice | 78.0% | 0.47% | Cloud |
| Fireflies Talk | 78.0% | 1.39% | Cloud |
| Soniox | 78.0% | 4.79% | Cloud |
| Gemini 3.5 Transcribe | 76.7% | 1.32% | Cloud |
| Spokenly | 76.0% | 0.56% | Cloud |
| Meta AI | 70.0% | 2.30% | Cloud |
| Kivi | 70.0% | 1.42% | Cloud |
| Monologue | 66.0% | 0.96% | Cloud |
| Claude Dictation | 66.0% | 0.82% | Cloud |
| **VoiceCtrl Online** | **65.6%** | **0.98%** | Cloud |
| ChatGPT Dictation | 65.3% | 1.16% | Cloud |
| Elchi | 64.0% | 1.63% | Cloud |
| **VoiceCtrl Offline** | **60.3%** | **0.90%** | **On device** |
| Cursor | 56.0% | 1.46% | Cloud |
| Perplexity | 53.3% | 1.83% | Cloud |
| FluidVoice Fluid Speech Pro | 50.0% | 1.68% | On device |
| Apple Dictation | 35.3% | 2.65% | On device |

**How VoiceCtrl was run**

- Version 4.1.0 on Windows, on 26 December 2026, with default settings, an empty Dictionary and a plain-text app as the target.
- All 151 recordings in the public dataset, once each. Nothing in the app was tuned on them, and the first full run is the one reported.
- Offline heard each recording at speaking pace, through the same code the app uses. Text was ready 2.4 seconds after the end of a recording at the median, and 4.0 seconds at the 95th percentile.
- Online used Gemini Flash-Lite, the default. One request timed out and is counted as not ready to send. It has no text to score, so "needs fixing" covers the other 150.

**How to read it**

- This is our own run, not an official entry.
- Drafts were scored with the benchmark's `amend-va` 0.2.1 scorer and its judge prompt, using Claude Opus 5.5. The published "needs fixing" figures use the same judge. The published "ready to send" figures need three of five judges to agree, and ours has the one.
- As a check, our judge was given 14 published examples first, and matched the published edit count on all 14.
- With 151 recordings, the 95% ranges are 52% to 68% for Offline and 58% to 73% for Online, so apps a few points apart are level.

To repeat the Offline run, use `live-files` in [`AccuracyBench`](../tools/AccuracyBench).

## Speech accuracy

Word error rate counts wrong, missing and extra words against the script that was read aloud, so lower is better.

**Held-out set:** 30 recordings, 1,189 words, across medicine, law, finance, sport, cooking, travel and more, chosen to be dense with names and jargon.

| Full Offline pipeline, with a Dictionary | Word errors |
| --- | --- |
| 4.0 | 15.2% (181 words) |
| **4.1** | **11.8%** (140 words) |

That's 23% fewer errors. A bootstrap over the recordings puts the improvement between 9% and 39% (95% interval). 4.0 was measured on 17 October 2026 and 4.1 on 26 December 2026, on the same recordings and PC.

**What the Dictionary corrector adds.** The same speech model output, on the 40-recording development set:

| Corrector | Word errors | Names and terms right |
| --- | --- | --- |
| None | 9.0% | 88 of 140 |
| 4.0's | 7.8% | 118 of 140 |
| **4.1's: spelling before sound, ordinary words protected** | **6.0%** | **122 of 140** |

Reading the errors showed the old corrector turning ordinary words into listed terms, like "free later" into "free LaTeX". Protecting ordinary English fixed that and raised the number of terms it gets right.

**How long a piece of audio should be.** Offline decodes while you talk, so the length of a piece is a trade between speed and accuracy. 10-second pieces cost 0.3 to 0.6 points of word error. 20-second pieces matched decoding the whole recording, so pieces are 20 to 26 seconds. [ADR 6](adr/0006-offline-decodes-pause-cut-pieces-while-talking.md)

## Cleanup quality

| Set | Cases | Result |
| --- | --- | --- |
| Per app: the same messages in email, chat, documents, AI prompts and other apps | 48 | **48 pass** |
| Style: formal to very casual, by kind of app | 40 | **40 pass** |
| Chat messages | 30 | **30 pass** |
| Grammar, held-out | 24 | **24 edits accepted by the guard, 19 of 20 slips fixed** |
| Grammar, from audio through the speech model | 62 | **62 edits accepted, 49 of 50 slips fixed** |

Measured on 18 December 2026 with the shipped model.

## The guard

The guard decides whether a model's edit may replace your words ([how it works](ARCHITECTURE.md#what-the-guard-allows)). It can be wrong in two ways: letting a bad edit through, or throwing a good one away.

Real dictations showed it doing the second. Someone who said "Here is the agenda" had a good edit refused, because the guard took "Here is" for the model's own preamble. After the rules were refined, **924 saved model answers were judged again** by the old guard and the new one. **36 verdicts changed, all from refused to accepted**, and each one was read to confirm it kept the speaker's words.

Saving every answer makes this cheap: a guard change can be tested against hundreds of real outputs without running a model.

## Email requests

"Write an email to Mark" is a request. "Make it shorter" is an edit. The first design looked for requests inside ordinary dictation. Blind tests showed that guessing from free speech has a cost in both directions, so the feature moved to the Rewrite keys, where you have already said you want something done. [ADR 5](adr/0005-email-requests-are-written.md)

| With the Rewrite keys | Result |
| --- | --- |
| Edits taken for an email request | **0 of 30** |
| Email requests recognised | **39 of 40** |

## Speed

**Rewrite by voice.** Model time after you let go, over 31 instructions. 29 pass in every row.

| Setup | Median | 95th percentile |
| --- | --- | --- |
| PC, before | 1.74 s | 3.29 s |
| PC, reading the text in while you speak | 1.39 s | 3.07 s |
| PC, drafter model | 1.08 s | 1.68 s |
| **PC, both** | **0.78 s** | **1.42 s** |
| 4-core laptop profile, before | 2.08 s | 3.70 s |
| **4-core laptop profile, both** | **0.96 s** | **2.00 s** |

The drafter is a 98 MB model that proposes the next words for the main model to confirm. It shipped because it cut the time while the same cases kept passing.

**Whole dictations.** From letting go to text ready, on the 4-core laptop profile, Clean level, measured before the drafter was added:

| Dictation | Time |
| --- | --- |
| 11 words | 2.4 s |
| Spoken list, 21 words | 5.3 s |
| Reply, 30 words | 1.8 s |
| 20 seconds of speech | 2.7 s |
| One minute of speech | 2.2 s |

A minute of speech is ready as quickly as a short message because most of it is decoded and tidied while you talk.

## The benches

- [`AccuracyBench`](../tools/AccuracyBench) replays recordings through any of the speech engines and scores words, names and timing.
- [`SmartCleanupBench`](../tools/SmartCleanupBench) runs written or spoken cases through the real prompt, model and guard: cleanup, layout, style, email requests, spoken symbols and Rewrite.

The recordings are a real person's voice, so they stay private.
