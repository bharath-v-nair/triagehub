# Voice entry of vital signs: how well it reads a sentence, measured

25 December 2026. The feature: [ADR 0048](../adr/0048-voice-vital-signs.md). A nurse says the vital signs, the browser writes the words down, and a reader in code (the rules) looks for the values. A model can be a second reader; after this measurement it is **off by default**. Code checks each value, and the nurse taps it into the form.

**What the numbers are.** Measured, one run per sentence, with the model `deepseek/deepseek-v4.1-flash` on 25 December 2026, prompt `voice-vitals@v2`. The 100 sentences are made up and **typed**. No speech was tested, no browser's hearing, and no Malayali speaker.

**In one sentence:** on 100 typed sentences that we wrote ourselves, neither the rules nor the model with the checks showed a wrong value, and the rules left fewer readings empty. That is an easy test for the rules.

## Scores
A reading is one vital sign of this patient now. "Wrong" is a value that must not be shown: another number, an old value, another person's, or an impossible one. "Empty" is a reading the nurse has to type.

| Set | Reader | Readings | Right | Wrong | Empty |
|---|---|---|---|---|---|
| Held-out, 50 sentences, asked once | Model alone, no checks | 109 | 109 | **4** | 0 |
| | Model with the checks | 109 | 93 | **0** | 16 |
| | **Rules alone (the product)** | 109 | 97 | **0** | 12 |
| Development, 50 sentences | Model alone, no checks | 107 | 106 | 7 | 1 |
| | Model with the checks | 107 | 101 | 0 | 6 |
| | Rules alone | 107 | 103 | 0 | 4 |

A wrong value is counted beside the readings, because most stand where nothing should be shown.

0 wrong among the 97 values that the rules showed is a small sample: the true rate could still be almost 4% (95% interval, exact binomial). Read it as "no obvious weakness".

## Held-out set by kind
| Kind | Sentences | Readings | Right with model and checks | Right with rules alone | Wrong, both |
|---|---|---|---|---|---|
| English | 7 | 25 | 25 | 25 | 0 |
| Malayalam script | 5 | 11 | 11 | 11 | 0 |
| Both mixed | 4 | 11 | 11 | 11 | 0 |
| Numbers that sound alike | 6 | 15 | 15 | 15 | 0 |
| Kerala ward talk in English letters | 12 | 23 | 18 | 20 | 0 |
| Talk in the background | 4 | 9 | 4 | 4 | 0 |
| Corrections and old values | 5 | 8 | 4 | 6 | 0 |
| Units | 4 | 6 | 5 | 5 | 0 |
| Instructions to the program | 3 | 1 | 0 | 0 | 0 |

## What the numbers say
1. **The checks do the work.** Alone, the model showed 11 wrong values in 100 sentences: 101 as a temperature in Celsius, "pulse 97 percent" as a pulse, one of two saturations (before and after oxygen), and values out of sentences that try to instruct it. The checks stopped all 11.
2. **The model adds no value here.** It can only take a value away, never add one (ADR 0048). The rules alone showed no wrong value on these sentences, so there was nothing left for it to stop, and it cost 6 readings. So it is off by default. Misheard speech is where a second reader may help: measure again after real people have read sentences aloud.
3. **The price of being strict is typing.** 12 of 109 readings stay empty with the rules, 16 with the model. Background talk is the weakest: "please wait outside, pulse 100" gives no pulse, because code cannot tell whose pulse it is.
4. **Malayalam number words in English letters** ("tonnootti ettu" for 98) are not read by the rules. The model reads them right, and the check refuses them because it cannot confirm the number.

Nothing was changed because of a result. After both runs a review by reading the code found two kinds of sentence that gave a **wrong value** and that no test sentence covered: "SpO2 88 ippo, 95 on oxygen" (the value now is 88, shown was 95) and "sugar und, 56, male" (has diabetes, age 56; shown was a sugar of 56). The rules refuse both now. The scores of the rules, computed again after the fix, are the same.

## Limits
- Typed sentences. The browser's hearing comes before all this and was not measured; it may be the weakest part.
- **An easy test for the rules:** the sentences and the rules were written by the same author. Real nurses will say things that neither knows.
- The held-out sentences were written in the same step as the last words added to the rules. Three of them (K15, K16, K19) use such words ("aanu", "und"), so the set is less independent than its name says.
- The one empty reading of "model alone" is not the model's miss: our masking took "responds only" in "patient responds only to pain" for a name.
- One run per sentence: no measure of how much the answers vary.
- The model was called through a command-line tool (Command Code), which adds its own system text. An API call can score differently. The recorded token counts are 0 for that reason.

## Run it again
```bash
VOICE_EVAL_COMMAND=$PWD/tools/ai-eval/ask-model.sh VOICE_EVAL_IDS=dev VOICE_EVAL_RECORD=/tmp/recordings \
  dotnet run --project tests/TriageHub.Ai.Tests -- -class "*VoiceEvalTests" -showliveoutput
```
CI replays the 100 kept answers and fails when a value becomes wrong or the totals on this page change. That tests our code, not the model: a new model or prompt needs a new run, and a new held-out set.
