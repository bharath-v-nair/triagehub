// Made-up paper forms (demo data). Each one: what is written on it (truth) and how the photo looks.
// `truth` uses the field names of the answer schema (src/Modules/Ai/Prompts/paper-photo). A field that is not there is blank on the paper.
// `unreadable`: something is written, and a person could not read it either.

/** The three forms of the hosted demo; their recorded answers are in src/Modules/Ai/Recordings. */
export const examples = [
  {
    id: 'example-1',
    truth: {
      day: '2026-08-03', examinedAt: '10:12', age: 54, ageUnit: 'years', sex: 'male',
      respiratoryRate: 28, spo2: 93, heartRate: 112, systolicBp: 150, diastolicBp: 90, avpu: 'alert',
      temperature: 98.6, temperatureUnit: 'F', grbsMgDl: 146,
      ticked: ['rr_less_than_10_or_greater_than_24_per_min', 'spo2_less_than_95_percent', 'pr_less_than_60_or_greater_than_100_per_min', 'chest_pain'],
    },
    look: { tilt: -1.2 },
  },
  {
    id: 'example-2',
    truth: {
      day: '2026-08-03', examinedAt: '11:40', age: 9, ageUnit: 'years', sex: 'female',
      respiratoryRate: 22, spo2: 98, heartRate: 96, avpu: 'alert',
      ticked: ['patent_airway', 'open_closed_fractures_of_hand_foot', 'fall_from_less_than_5_stairs'],
    },
    unreadable: ['temperature', 'systolicBp'],
    look: { tilt: 0.8, light: 0.85 },
  },
];
