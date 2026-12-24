/**
 * One place that turns the codes the app stores (G.O. 998/2020 form items, rule ids, triage answers, flags) into the
 * words a clinician reads. Wording follows the G.O. form (docs/sources/go-998-triage-format.md) and the rule
 * labels in rules/, in sentence case with the abbreviations doctors use (SpO₂, GCS, AVPU, SBP, DBP). A code not listed
 * here is never shown raw: underscores become spaces and the first letter is capitalised.
 */
export const LABELS: Readonly<Record<string, string>> = {
  // Form items and rules (rules/v1, rules/v2): the id a rule fires is also the item the nurse ticks.
  noisy_breathing_stridor: 'Noisy breathing / stridor',
  gap_airway_threatened_or_obstructed: 'Airway threatened or obstructed',
  rr_less_than_10_or_greater_than_24_per_min: 'RR < 10 or > 24 / min',
  spo2_less_than_95_percent: 'SpO₂ <95%',
  gap_spo2_95_upward: 'SpO₂ exactly 95%',
  pr_less_than_60_or_greater_than_100_per_min: 'PR <60 or >100 /min',
  sbp_less_than_90_or_greater_than_200_mmhg: 'SBP <90 or >200 mmHg',
  gap_sbp_90_upward: 'SBP exactly 90 mmHg',
  dbp_greater_than_120_mmhg: 'DBP >120 mmHg',
  p_u_score_on_avpu_or_gcs_less_than_12: 'P/U score on AVPU or GCS <12',
  gap_gcs_12_upward: 'GCS exactly 12',
  cervical_spine_injury_with_sbc_less_than_15: 'Cervical spine injury with SBC <15',
  gap_sbc_15_upward: 'Cervical spine injury with SBC exactly 15',
  chest_pain: 'Chest pain',
  altered_sensorium: 'Altered sensorium',
  stroke_fast: 'Stroke (FAST)',
  poisoning_with_unstable_signs: 'Poisoning with unstable signs',
  active_seizure: 'Active seizure',
  h_o_syncope: 'H/o syncope',
  hanging_drowning_electrocution: 'Hanging / drowning / electrocution',
  heat_stroke: 'Heat stroke',
  snake_scorpion_bite: 'Snake / scorpion bite',
  amenorrhoea_with_bleeding_pv: 'Amenorrhoea with bleeding PV',
  active_bleed_hematemesis_haemoptysis_epistaxis_haematuria:
    'Active bleed (hematemesis, haemoptysis, epistaxis, haematuria)',
  high_grade_fever_with_delirium: 'High grade fever with delirium',
  pallor_with_oedema_breathlessness: 'Pallor with oedema / breathlessness',
  burn_greater_than_20_percent_bsa_or_burns_of_special_areas:
    'Burn >20% BSA or burns of special areas',
  gap_burn_20_percent_upward: 'Burn exactly 20% BSA',
  stab_wound_or_penetrating_injury_head_neck_chest_abdomen_groin:
    'Stab wound or penetrating injury (head, neck, chest, abdomen, groin)',
  major_vascular_injury: 'Major vascular injury',
  open_fractures_except_hand_foot: 'Open fractures except hand & foot',
  two_or_more_long_bone_fractures: 'Two or more long bone fractures',
  pelvic_fracture: 'Pelvic fracture',
  flail_chest_paradoxical_respiration: 'Flail chest / paradoxical respiration',
  s_c_emphysema_or_seat_belt_mark: 'S/c emphysema or seat belt mark',
  visible_neck_swelling: 'Visible neck swelling',
  multiple_injuries: 'Multiple injuries',
  suspected_sexual_assault: 'Suspected sexual assault',
  fall_from_3_times_height_of_patient: 'Fall from 3 times height of patient',
  gap_fall_3x_height_upward: 'Fall from exactly 3 times height of patient',
  fall_from_greater_than_5_stairs: 'Fall from >5 stairs',
  gap_fall_5_stairs_upward: 'Fall from exactly 5 stairs',
  stuck_between_2_heavy_vehicles: 'Stuck between 2 heavy vehicles',
  roll_over_injury: 'Roll over injury',
  railway_track_injury: 'Railway track injury',
  co_passenger_death: 'Co-passenger death',
  ejection: 'Ejection',
  prolonged_extrication: 'Prolonged extrication',
  steering_wheel_injury: 'Steering wheel injury',
  patent_airway: 'Patent airway',
  rr_10_to_24_per_min: 'RR 10 to 24 / min',
  spo2_greater_than_95_percent: 'SpO₂ >95%',
  sbp_greater_than_90_mmhg: 'SBP > 90 mmHg',
  v_on_avpu_or_gcs_13_or_14: 'V on AVPU or GCS = 13 or 14',
  cervical_spine_injury_with_sbc_greater_than_15: 'Cervical spine injury with SBC >15',
  post_ictal_stage: 'Post-ictal stage',
  acute_pain_abdomen_gastroenteritis: 'Acute pain abdomen / gastroenteritis',
  fever_with_headache_chest_pain_jaundice: 'Fever with headache / chest pain / jaundice',
  fever_with_immunosuppression: 'Fever with immunosuppression',
  drug_overdose: 'Drug overdose',
  poisoning_with_stable_vital_signs: 'Poisoning with stable vital signs',
  headache: 'Headache',
  vertigo: 'Vertigo',
  obstipation_constipation: 'Obstipation / constipation',
  retention_of_urine: 'Retention of urine',
  painful_bleeding_pr: 'Painful bleeding PR',
  painful_swelling_ulcers: 'Painful swelling / ulcers',
  pallor_or_known_anaemia_for_transfusion: 'Pallor or known anaemia for transfusion',
  painful_neck_back_joint: 'Painful neck / back / joint',
  agitated_patient: 'Agitated patient',
  red_eye: 'Red eye',
  burns_greater_than_10_but_less_than_20_percent_bsa: 'Burns >10% but <20% BSA',
  gap_burn_10_percent_yellow: 'Burn exactly 10% BSA',
  bullous_skin_lesions: 'Bullous skin lesions',
  animal_bite: 'Animal bite',
  open_closed_fractures_of_hand_foot: 'Open / closed fractures of hand & foot',
  isolated_long_bone_fracture: 'Isolated long bone fracture',
  minor_head_injury: 'Minor head injury',
  suspected_child_or_elderly_abuse: 'Suspected child or elderly abuse',
  fall_from_less_than_3_times_height_of_patient: 'Fall from < 3 times height of patient',
  fall_from_less_than_5_stairs: 'Fall from < 5 stairs',
  stable_spine_injury_any: 'Stable spine injury (any)',
  pregnancy_with_injury: 'Pregnancy with injury',
  green_patent_airway: 'Patent airway',
  green_rr_10_to_24_per_min: 'RR 10 to 24 / min',
  green_spo2_greater_than_95_percent: 'SpO₂ >95%',
  green_sbp_greater_than_90_mmhg: 'SBP > 90 mmHg',
  green_v_on_avpu_or_gcs_13_or_14: 'V on AVPU or GCS = 13 or 14',
  green_cervical_spine_injury_with_sbc_greater_than_15: 'Cervical spine injury with SBC >15',
  fever: 'Fever',
  minor_symptoms_of_existing_illness: 'Minor symptoms of existing illness',
  minor_symptoms_and_low_risk_conditions_cough_cold_etc:
    'Minor symptoms & low risk conditions (cough, cold, etc)',
  for_medicolegal_examination_or_fitness: 'For medicolegal examination or fitness',
  urticaria_or_skin_rash: 'Urticaria or skin rash',
  abrasions_lacerations: 'Abrasions & lacerations',
  contusions_bruises: 'Contusions & bruises',
  isolated_fracture_of_small_bones_of_hand_foot: 'Isolated fracture of small bones of hand & foot',
  gap_child_under_1_rr: 'Under 1 year: RR < 25 or > 50 / min',
  gap_child_under_1_hr: 'Under 1 year: PR < 90 or > 180 / min',
  gap_child_under_1_spo2: 'Under 1 year: SpO₂ < 92%',
  gap_child_under_1_sbp: 'Under 1 year (1-11 months; neonates excluded): SBP < 70 mmHg',
  gap_child_1_to_5_rr: '1-5 years: RR < 20 or > 40 / min',
  gap_child_1_to_5_hr: '1-5 years: PR < 80 or > 160 / min',
  gap_child_1_to_5_spo2: '1-5 years: SpO₂ < 92%',
  gap_child_1_to_5_sbp: '1-5 years: SBP < 70 + 2 x age in years',
  gap_child_6_to_12_rr: '6-12 years: RR < 10 or > 30 / min',
  gap_child_6_to_12_hr: '6-12 years: PR < 70 or > 140 / min',
  gap_child_6_to_12_spo2: '6-12 years: SpO₂ < 92%',
  gap_child_6_to_12_sbp:
    '6-12 years: SBP < 70 + 2 x age in years up to 10 years, < 90 mmHg from 11 years',
  gap_child_13_to_17_rr: '13-17 years: RR < 10 or > 30 / min',
  gap_child_13_to_17_hr: '13-17 years: PR < 60 or > 130 / min',
  gap_child_13_to_17_spo2: '13-17 years: SpO₂ < 92%',
  gap_child_13_to_17_sbp: '13-17 years: SBP < 90 mmHg',
  gap_pregnancy_hr: 'Pregnant: PR > 130 or < 60 / min',
  gap_pregnancy_rr: 'Pregnant: RR > 30 or < 16 / min',
  gap_pregnancy_sbp: 'Pregnant: SBP >= 160 or <= 80 mmHg',
  gap_pregnancy_spo2: 'Pregnant: SpO₂ < 92%',
  gap_pregnancy_fetal_hr: 'Pregnant: fetal heart rate < 110 or > 160 / min',
  gap_grbs_below_54_mg_dl: 'GRBS < 54 mg/dL',
  alert_grbs_below_70_mg_dl: 'GRBS 54-69 mg/dL: doctor alert, no zone effect',
  alert_neonate_separate_pathway: 'Neonate (under 1 month): separate pathway',
  gap_age_missing: 'Age not entered: adult limits used; enter age or estimated age',
  gap_no_pulse: 'No pulse felt',
  alert_no_pulse_unresponsive: 'No pulse on arrival: doctor now',

  // Validation flags the server stores on a triage or arrival.
  after_disposition: 'Triaged after the disposition',
  amend_reason_missing: 'Amendment reason missing',
  clock_skew: 'Tablet clock differs from the server',
  device_time_missing: 'Tablet time missing',
  doctor_not_on_shift: 'Doctor not on shift',
  given_by_unknown: 'Given by unknown staff',
  no_rule_version_in_effect: 'No rule version in effect',
  override_reason_missing: 'Override reason missing',
  performed_at_in_future: 'Time is in the future',
  performed_over_60_min_before_entry: 'Entered over 60 min after it was done',
  reason_missing: 'Reason missing',
  remark_too_long: 'Remark too long',
  server_evaluation_failed: 'Server could not check the rules',
  stale_rule_version: 'Old rule version',
  stub_linked_by_hand: 'Linked to the patient by hand',
  stub_unmatched: 'Tablet triage matched no arrival',
  supersedes_missing: 'Corrected record missing',
  supersedes_unknown: 'Corrected record not found',
  temperature_missing: 'Temperature missing',
  uhid_clash: 'UHID already used',
  unknown_rule_version: 'Unknown rule version',
  zone_conflict: 'Another triage gave a different zone',
};

/**
 * Answers to the form's choice questions, per question: words like "pain" or "voice" are only an AVPU answer when the
 * question is AVPU, so free text the nurse typed is never read as a code.
 */
export const ANSWERS: Readonly<Record<string, Readonly<Record<string, string>>>> = {
  sex: { male: 'Male', female: 'Female', other: 'Other', unknown: 'Unknown' },
  pregnancy: {
    not_applicable: 'Not applicable',
    not_pregnant: 'Not pregnant',
    pregnant: 'Pregnant',
    unknown: 'Unknown',
  },
  airway: { patent: 'Patent', threatened: 'Threatened', obstructed: 'Obstructed' },
  avpu: {
    alert: 'Alert',
    voice: 'Responds to voice',
    pain: 'Responds to pain',
    unresponsive: 'Unresponsive',
  },
  cervicalSpine: { no: 'No', suspected: 'Suspected', not_assessed: 'Not assessed' },
};

/** The words for the answer to one choice question; an answer not listed reads like {@link label}'s fallback. */
export function answer(question: string, code: string | null | undefined): string {
  if (code === null || code === undefined) return '';
  return ANSWERS[question]?.[code] ?? fallback(code);
}

/** The clinician's words for a stored code; an unknown code reads as words, never with underscores. */
export function label(code: string | null | undefined): string {
  if (code === null || code === undefined) return '';
  return LABELS[code] ?? fallback(code);
}

function fallback(code: string): string {
  const words = code.replace(/_+/g, ' ').replace(/\s+/g, ' ').trim();
  return words.replace(/^./, (c) => c.toUpperCase());
}

/** Several codes as one line, in the order given. */
export function labels(
  codes: readonly (string | null | undefined)[] | null | undefined,
  sep = ' · ',
): string {
  return (codes ?? []).map(label).filter(Boolean).join(sep);
}
