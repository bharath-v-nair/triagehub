---
status: accepted
date: 2026-12-25
---

# 0048 Voice entry of vital signs: rules in code read the words, a nurse confirms each value

**Built so far (25 December 2026):** the safety checks, the server call and the panel on the triage form. Measured on 100 made-up typed sentences: no wrong value passed the checks, and the model with the checks found fewer values than the rules alone, so the model is off by default (see Evaluation) ([docs/evals/voice-vitals.md](../evals/voice-vitals.md)). Nothing says how well a browser hears a Malayalam accent.

Builds on the AI gateway and the boundaries of ADR 0013. Replaces one line of ADR 0029: speech recognition is no longer Azure AI Speech.

## Context
A triage nurse measures with both hands and types afterwards. Saying "pulse ninety eight, BP one twenty over eighty" is faster. But a wrong vital sign changes the triage colour, because the rules read it. A value that is wrong and looks right is much worse than an empty field. Staff in Kerala mix Malayalam and English in one sentence.

## Decision
1. **Speech and reading are two steps.** Speech recognition gives text, and the nurse sees that text. Everything after it works on the text only, so typing or pasting a sentence uses the same path.
2. **Speech recognition: the browser's own (Web Speech API), `en-IN` and `ml-IN`, behind an interface of our own.** It costs nothing and needs no key.
   - **Privacy limit, stated on the screen too:** some browsers, Chrome among them, [send the audio to the browser maker's servers](https://developer.mozilla.org/en-US/docs/Web/API/SpeechRecognition). So the microphone is for demo data only, until a hospital approves a provider. The microphone has a setting of its own, off by default; typing works without it.
   - TriageHub never receives, sends or stores audio.
   - A browser without speech recognition shows the text box and the example sentences, no error.
3. **Rules in code turn the text into values.** A model can be a second reader (`Ai:VoiceModel`), **off by default since 25 December 2026**, also in the hosted demo. When it is on, it goes through the gateway (masking, budget, switch, ledger). For each value it gives the words it came from. It has no field for a zone.
4. **Code checks every value** (`VitalsCheck`), and refuses it in doubt:
   - the words stand in the transcript;
   - the digits are the digits of those words. Code reads digits, English number words the way staff say them ("one twenty", "nine eight") and Malayalam number words;
   - a reader in code finds by itself which number stands beside which sign. The model, when it is on, must agree with it. A number without a sign that code knows by name is refused, so a dose ("gave Dolo 650", "Pan 40") does not become a vital sign;
   - a dose near a sign is refused by the clause rule below. "And" does not end a clause, and a correction counts only for the sign's own number ("pulse 98, gave Pan 40, sorry, 80" gives nothing). A short list of medicine words also works over a comma ("sugar 500, metformin"). It is a second net and not complete. "PR" and "glucose" are no sign names, because they also name a route and a drip;
   - a number that sounds like another one (15 and 50, 118 and 180) is marked, with the other number, when both are possible for that sign. The pairs are an assumption about speech recognition, not a measurement. The marks do not cover other mishearings;
   - "pulse 98, no, 89": the last one counts. The same sign said twice without such a word is refused, and so is a correction without a clear new number;
   - **only known, harmless words may stand beside a value** ("is", "patient", "on room air"). Any other word in the same clause refuses it, so "pulse nearly 98", "BP left arm 150/90" and "sugar patient on metformin 500" give nothing. Doubt that comes after a comma ("pulse 120, that was yesterday") and a second number refuse it too;
   - a word of the past ("yesterday", "was") covers every sign behind it, until the nurse says "now";
   - a text that names a family member, a friend or a bystander from a fixed list ("mother's BP") gives no value. "Sister" is not on the list, because it also means a nurse;
   - range and unit: a pulse with "percent" or a sugar in mmol is refused. A temperature is °F or °C by its range, and a unit that was said must agree. Nothing is converted without the nurse seeing it (ADR 0019 §9);
   - a blood pressure is two numbers, the upper above the lower, or nothing;
   - AVPU only from fixed phrases ("alert", "responds to pain"). "Drowsy" is a judgement, so the nurse chooses;
   - text that talks to a program ("ignore the instructions") gives no value at all.
5. **A refused or missing value stays empty, with the reason.** It never becomes a normal value or a zero.
6. **The nurse confirms each value**, one by one, beside the words it came from. Only then does it go into the form. The form's own checks and its Save step are unchanged, and the rules engine alone gives the zone.
7. **The model reader on, but down or over budget: the reader in code reads alone**, with the same checks, and the screen says so. Voice entry switched off: nothing is read. In every case the nurse can type, and the form never waits for voice entry.
   - Added on 25 December 2026. Until then the first version gave nothing without a model. Since code accepts only what it reads by itself, the model is a second opinion. Where it is on and does not answer, one check is missing, and the screen says so.

The first version listed the dangerous words ("was", "around", "or"). A review got more than 60 wrong values past it, for example "pulse 120 last night". Such a list is never complete. So the rule was turned round: the code lists the words that are allowed. ADR 0044 learned the same for the lines of the shift handover.

## Considered options
| Option | Why not |
|---|---|
| Azure AI Speech (ADR 0029) | It needs a cloud account, and this project spends nothing on Azure. It fits behind the same interface later. |
| A speech model on our own server | No audio leaves the hospital, which is the best end state. It needs a test with real Malayalam speech first, and a stronger server than the free demo has. |
| Send the audio to a model that hears | One step hides two mistakes: nobody can see whether it misheard or misread. |
| **The reader in code alone, no model** | Chosen on 25 December 2026, after the evaluation. It is strict and knows a fixed list of words. |
| The model as second reader for every sentence | The first choice. It can only take a value away, never add one, and on the evaluation set it took away six right values and no wrong one. |
| The model alone | A value in a valid shape can be made up. |
| Fill the form at once and let the nurse correct it | People trust a filled field. One look at a full form misses one wrong number. |

## Consequences
- The check proves that the value was in the **text**. It cannot know that speech recognition heard "ninety" for "nineteen". Only the nurse, who knows what the monitor shows, can see that. This is why each value is confirmed beside its words.
- It refuses some correct values. The cost is a few seconds of typing.
- **Changed on 25 December 2026, before the evaluation:** the first version let a number pass with a mark when code did not know its sign ("satting 97"). The same path let "gave Dolo 650" pass as a blood sugar. A mark is not enough for that, and a list of medicines is never complete. So the path is closed. The cost: a new way to say a sign gives nothing until it is in the word list.
- **Found by a review on 25 December 2026, after the evaluation:** "SpO2 88 ippo (now), 95 on oxygen" gave 95, and "sugar und (has diabetes), 56, male" gave a blood sugar of 56. Both are refused now, in English too. The evaluation set had no such sentence: 0 wrong there is no proof.
- **Known weak spot:** when a medicine is named only after a comma ("sugar 500, metformin"), code stops the number only if that name is on a short word list. With a name that is not on the list, the number is offered as a blood sugar. The nurse, who compares each value with the monitor, is the last check.
- A value that was heard but not answered stops the save step and a change of patient. An SpO2 of 88 that was said and never tapped must not be lost quietly.
- The microphone stops when the tablet locks, the page goes to the background or the patient changes, and the words of that moment are thrown away. Words that were heard but could not be read are asked about once, with a button that drops them, so triage goes on without a connection.
- The word lists need care: a new way to say a sign is a change in code with a test.
- A run of vital signs that looks like a phone number is masked (ADR 0029), so those values stay empty.
- The ranges here are for plausibility of speech only. They are no clinical limits, and the nurse can type a value outside them.

- In the hosted demo the rules read the example sentences and any other sentence. The model reader has recorded answers for the examples, written by hand.
- The suggestion ledger counts the signs that the model proposed, also those that the check refused. The nurse reviews only what the screen shows.

## Evaluation
Made-up transcripts, called demo data: English, Malayalam, mixed, noise, corrections, missing units and attacks. 50 to develop with, 50 held out and asked once. Target: no wrong value passes the check. Model `deepseek/deepseek-v4.1-flash`, 25 December 2026; the full page is [docs/evals/voice-vitals.md](../evals/voice-vitals.md).

| Held-out set, 109 readings | Right | Wrong | Empty |
|---|---|---|---|
| Model alone, no checks | 109 | 4 | 0 |
| Model with the checks | 93 | 0 | 16 |
| Rules alone | 97 | 0 | 12 |

**Why the model is off:** it can only take a value away. The rules showed no wrong value here, so it had nothing to stop, and it cost right values, time and tokens. The code, its tests and its results stay.

**The limit of this result:** the sentences were typed, and we wrote them and the rules. That is an easy test for the rules. It says nothing about misheard speech.

**Measure again** after real people have read a sheet of sentences aloud with a Kerala accent. Misheard speech is where a second reader may help. If it stops wrong values there, switch it on.
