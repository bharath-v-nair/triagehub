TriageHub data freeze 1: Final analysis, demo data of the whole planned study
Generated demo data. No real patient is in these files.

Made: 2027-02-27 10:00 IST, from the study data of 2027-02-27 10:00 IST.
Included: every visit up to 2027-02-25 at 7 sites. Training visits are left out.
Visits: 13742 of 12354 people (S01 3446, S02 2377, S03 1916, S04 1682, S05 1573, S06 1364, S07 1384).
A visit that was still going on at the refresh, or that a tablet without network had not sent yet, is incomplete or not here.
Answers to data queries closed after the refresh are included.
Data queries not closed yet: 0. Their values are the ones from the site's record.

Files
  visits.csv           one row for each visit, first triage only
  data-queries.csv     each question to a site and its answer. applied = 1: visits.csv takes the answer into account
  data-dictionary.csv  what each column of visits.csv means, its unit and its codes
  manifest.json        rows, size and SHA-256 of each file
Text is UTF-8. An empty cell is a missing value.

Privacy
  No name, phone, address, hospital number, birth date or staff name. Ids are random.
  Exact times are kept, because the study measures minutes. So the files are still personal data: do not share them.
  Age is in 5-year bands. 0 visits have their age band left out: fewer than 5 people share that sex and age band, or the
  person has another visit like that. If a site corrects an age, two freezes together can tell a band that one leaves out.

Records the checks still find in visits.csv
  duplicate_registration: 2
  heart_rate_missing: 106
  late_entry: 122
  override_reason_missing: 77
  phone_reason_missing: 65
  respiratory_rate_missing: 55
  spo2_impossible: 70
  spo2_missing: 100
  systolic_bp_missing: 102
  temperature_missing: 130

To check a file: shasum -a 256 visits.csv, then compare with manifest.json.
