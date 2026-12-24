/** The boxes of the G.O. 998/2020 form as they stand on the paper: by zone, then by column (docs/sources/go-998-triage-format.md). */
export interface Band {
  zone: 'red' | 'yellow' | 'green';
  groups: readonly { title: string; items: readonly string[] }[];
}

/** The Green column prints the normal findings of the Yellow one again: they are ticked once, in Yellow. */
export const BANDS: readonly Band[] = [
  {
    zone: 'red',
    groups: [
      {
        title: 'Physiological',
        items: [
          'noisy_breathing_stridor',
          'rr_less_than_10_or_greater_than_24_per_min',
          'spo2_less_than_95_percent',
          'pr_less_than_60_or_greater_than_100_per_min',
          'sbp_less_than_90_or_greater_than_200_mmhg',
          'dbp_greater_than_120_mmhg',
          'p_u_score_on_avpu_or_gcs_less_than_12',
          'cervical_spine_injury_with_sbc_less_than_15',
        ],
      },
      {
        title: 'Medical',
        items: [
          'chest_pain',
          'altered_sensorium',
          'stroke_fast',
          'poisoning_with_unstable_signs',
          'active_seizure',
          'h_o_syncope',
          'hanging_drowning_electrocution',
          'heat_stroke',
          'snake_scorpion_bite',
          'amenorrhoea_with_bleeding_pv',
          'active_bleed_hematemesis_haemoptysis_epistaxis_haematuria',
          'high_grade_fever_with_delirium',
          'pallor_with_oedema_breathlessness',
          'burn_greater_than_20_percent_bsa_or_burns_of_special_areas',
        ],
      },
      {
        title: 'Injuries',
        items: [
          'stab_wound_or_penetrating_injury_head_neck_chest_abdomen_groin',
          'major_vascular_injury',
          'open_fractures_except_hand_foot',
          'two_or_more_long_bone_fractures',
          'pelvic_fracture',
          'flail_chest_paradoxical_respiration',
          's_c_emphysema_or_seat_belt_mark',
          'visible_neck_swelling',
          'multiple_injuries',
          'suspected_sexual_assault',
        ],
      },
      {
        title: 'Mechanism of injury',
        items: [
          'fall_from_3_times_height_of_patient',
          'fall_from_greater_than_5_stairs',
          'stuck_between_2_heavy_vehicles',
          'roll_over_injury',
          'railway_track_injury',
          'co_passenger_death',
          'ejection',
          'prolonged_extrication',
          'steering_wheel_injury',
        ],
      },
    ],
  },
  {
    zone: 'yellow',
    groups: [
      {
        title: 'Physiological',
        items: [
          'patent_airway',
          'rr_10_to_24_per_min',
          'spo2_greater_than_95_percent',
          'sbp_greater_than_90_mmhg',
          'v_on_avpu_or_gcs_13_or_14',
          'cervical_spine_injury_with_sbc_greater_than_15',
        ],
      },
      {
        title: 'Medical',
        items: [
          'post_ictal_stage',
          'acute_pain_abdomen_gastroenteritis',
          'fever_with_headache_chest_pain_jaundice',
          'fever_with_immunosuppression',
          'drug_overdose',
          'poisoning_with_stable_vital_signs',
          'headache',
          'vertigo',
          'obstipation_constipation',
          'retention_of_urine',
          'painful_bleeding_pr',
          'painful_swelling_ulcers',
          'pallor_or_known_anaemia_for_transfusion',
          'painful_neck_back_joint',
          'agitated_patient',
          'red_eye',
          'burns_greater_than_10_but_less_than_20_percent_bsa',
          'bullous_skin_lesions',
          'animal_bite',
        ],
      },
      {
        title: 'Injuries',
        items: [
          'open_closed_fractures_of_hand_foot',
          'isolated_long_bone_fracture',
          'minor_head_injury',
        ],
      },
      {
        title: 'Mechanism of injury',
        items: [
          'suspected_child_or_elderly_abuse',
          'fall_from_less_than_3_times_height_of_patient',
          'fall_from_less_than_5_stairs',
          'stable_spine_injury_any',
          'pregnancy_with_injury',
        ],
      },
    ],
  },
  {
    zone: 'green',
    groups: [
      {
        title: 'Medical',
        items: [
          'fever',
          'minor_symptoms_of_existing_illness',
          'minor_symptoms_and_low_risk_conditions_cough_cold_etc',
          'for_medicolegal_examination_or_fitness',
          'urticaria_or_skin_rash',
        ],
      },
      {
        title: 'Injuries',
        items: [
          'abrasions_lacerations',
          'contusions_bruises',
          'isolated_fracture_of_small_bones_of_hand_foot',
        ],
      },
    ],
  },
];

export const ITEMS: readonly string[] = BANDS.flatMap((b) => b.groups.flatMap((g) => g.items));
