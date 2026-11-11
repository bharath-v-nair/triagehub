using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TriageHub.Synthetic;

/// <summary>
/// The synthetic ED doctors: three per site per shift (IST 08-14, 14-20, 20-08), with fictional Kerala-style names, so the
/// board's "With" column names a doctor. The doctor who sees a patient is one of that shift's three, picked from the arrival id.
/// <para>
/// The board names a doctor only while they are on shift (<c>GET /staff/doctors-on-shift</c>: a Doctor role at the site and
/// an open shift sign-in there), so the live feed keeps a shift sign-in per doctor, open from the shift start until
/// <see cref="Handover"/> after its end. These rows carry no password, PIN or usable token: nobody can sign in as them.
/// </para>
/// </summary>
public static class Doctors
{
    public const int PerShift = 3;

    /// <summary>How long a doctor stays signed in after the shift ends, so patients they saw before handover keep their name.</summary>
    public static readonly TimeSpan Handover = TimeSpan.FromHours(4);

    private static readonly int[] ShiftStartHours = [8, 14, 20];

    private static readonly string[] FirstNames =
    [
        "Anjali", "Arun", "Deepa", "Faisal", "Gopika", "Hari", "Jaseena", "Joseph", "Lakshmi", "Manoj", "Nikhila",
        "Rahul", "Reshma", "Sajid", "Sreeja", "Thomas", "Vineeth", "Divya", "Anoop", "Meera", "Shabna",
    ];

    private static readonly string[] Surnames =
    [
        "Menon", "Nair", "Pillai", "Kurian", "Varghese", "Krishnan", "Rasheed", "Panicker", "Warrier", "Abraham", "Mathew",
        "Jose", "Haneef", "Unnikrishnan", "Raghavan",
    ];

    /// <summary>The shift (0 morning, 1 evening, 2 night) holding <paramref name="at"/>, and when it started.</summary>
    public static (int Shift, DateTimeOffset Start) ShiftAt(DateTimeOffset at)
    {
        var ist = at.ToOffset(Generator.Ist);
        var day = new DateTimeOffset(ist.Year, ist.Month, ist.Day, 0, 0, 0, Generator.Ist);
        return ist.Hour switch
        {
            < 8 => (2, day.AddDays(-1).AddHours(20)),
            < 14 => (0, day.AddHours(8)),
            < 20 => (1, day.AddHours(14)),
            _ => (2, day.AddHours(20)),
        };
    }

    public static TimeSpan Length(int shift) => TimeSpan.FromHours(shift == 2 ? 12 : 6);

    /// <summary>Every shift change strictly after <paramref name="from"/> and before <paramref name="to"/>.</summary>
    public static IEnumerable<DateTimeOffset> ChangesBetween(DateTimeOffset from, DateTimeOffset to)
    {
        var (shift, start) = ShiftAt(from);
        for (var next = start + Length(shift); next < to; next = ShiftAt(next).Start + Length(ShiftAt(next).Shift))
        {
            yield return next;
        }
    }

    public static Guid Id(int site, int shift, int k) => Guid.Parse($"01930000-0006-7000-8000-{Index(site, shift, k):000000000000}");

    public static string Name(int site, int shift, int k)
    {
        var i = Index(site, shift, k);
        return $"Dr. {FirstNames[i % FirstNames.Length]} {Surnames[i * 7 % Surnames.Length]}";
    }

    /// <summary>The doctor who saw an arrival at <paramref name="seenAt"/>: one of that shift's doctors at the site.</summary>
    public static Guid For(int site, DateTimeOffset seenAt, Guid arrivalId) =>
        Id(site, ShiftAt(seenAt).Shift, (int)(BitConverter.ToUInt32(arrivalId.ToByteArray(), 12) % PerShift));

    /// <summary>Every synthetic doctor with a Doctor role at their site; rows already present are skipped.</summary>
    public static string StaffSql()
    {
        var sql = new StringBuilder(SqlWriter.Begin);
        for (var site = 1; site <= 7; site++)
        {
            for (var shift = 0; shift < ShiftStartHours.Length; shift++)
            {
                for (var k = 0; k < PerShift; k++)
                {
                    var i = Index(site, shift, k);
                    sql.Append(CultureInfo.InvariantCulture, $"""
                        insert into identity.staff (id, user_name, display_name, is_active)
                        values ('{Id(site, shift, k)}', 'syn.doctor.s{site:00}.{shift}{k}', '{Name(site, shift, k)}', true)
                        on conflict (id) do nothing;
                        insert into identity.staff_role (id, staff_id, role, site_id, valid_from)
                        values ('01930000-0007-7000-8000-{i:000000000000}', '{Id(site, shift, k)}', 'Doctor', '{Ids.Site(site)}', timestamptz '2026-01-01 00:00+05:30')
                        on conflict (id) do nothing;

                        """);
                }
            }
        }

        return sql.Append(SqlWriter.Commit).ToString();
    }

    /// <summary>
    /// The shift sign-ins on each site's workstation for the shift holding <paramref name="now"/>, the one before it (still
    /// in handover) and the next one (it counts as on shift only from its start, so patients handed over at the change never
    /// wait for the next refresh to name a doctor). They end at their expiry, so a doctor's sign-in on the next day's shift never clashes with the old one.
    /// </summary>
    public static string SessionsSql(DateTimeOffset now)
    {
        var sql = new StringBuilder(SqlWriter.Begin);
        var (shift, start) = ShiftAt(now);
        var previous = ShiftAt(start.AddMinutes(-1));
        var next = ShiftAt(start + Length(shift));
        foreach (var (s, from) in new[] { (shift, start), previous, next })
        {
            var expires = from + Length(s) + Handover;
            for (var site = 1; site <= 7; site++)
            {
                for (var k = 0; k < PerShift; k++)
                {
                    var id = SessionId(Id(site, s, k), from);
                    sql.Append(CultureInfo.InvariantCulture, $"""
                        insert into identity.device_session (id, site_id, device_id, staff_id, shift_started_at, expires_at, token_hash, pin_failures, last_activity_at, ended_at)
                        values ('{id}', '{Ids.Site(site)}', '{SqlWriter.SeededDevice(site, 3)}', '{Id(site, s, k)}', {T(from)}, {T(expires)}, 'synthetic-no-token-{id:N}', 0, {T(from)}, {T(expires)})
                        on conflict (id) do nothing;

                        """);
                }
            }
        }

        return sql.Append(SqlWriter.Commit).ToString();
    }

    private static int Index(int site, int shift, int k) => (site - 1) * ShiftStartHours.Length * PerShift + shift * PerShift + k;

    private static Guid SessionId(Guid staff, DateTimeOffset shiftStart)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{staff}:{shiftStart.ToUnixTimeSeconds()}"));
        hash[6] = (byte)(0x70 | (hash[6] & 0x0F));
        hash[8] = (byte)(0x80 | (hash[8] & 0x3F));
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    private static string T(DateTimeOffset t) => $"'{t.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)}'";
}
