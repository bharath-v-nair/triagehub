import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  signal,
} from '@angular/core';
import { DatePipe, DecimalPipe, PercentPipe } from '@angular/common';
import { Icon } from '../../ui/icon';
import {
  ago,
  alertText,
  barGeometry,
  deviceGroups,
  displayStatus,
  headline,
  kindLabel,
  linePath,
  niceMax,
  secondsSince,
  unsentText,
  type OpsDevice,
} from './ops';
import { OpsFeed } from './ops-feed';

/** Response-time targets (docs/nfr.md N1, N2). */
const WRITE_TARGET_MS = 300;
const READ_TARGET_MS = 500;
const W = 600;
const H = 140;

/**
 * S7 live ops (step 1.11) in direction D: the most urgent thing first (an N33 device alert, a database or live-update
 * problem), then the figures against their targets, the last hour, and every device with what it holds unsent. For the
 * system admin across all sites; a hospital manager sees their own site's devices. No patient data anywhere on it.
 */
@Component({
  selector: 'th-ops-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, DatePipe, DecimalPipe, PercentPipe],
  templateUrl: './ops-screen.html',
  styleUrl: './ops-screen.css',
})
export class OpsScreen {
  protected readonly feed = new OpsFeed(inject(HttpClient));
  protected readonly now = signal(Date.now());
  protected readonly W = W;
  protected readonly H = H;
  protected readonly writeTarget = WRITE_TARGET_MS;
  protected readonly readTarget = READ_TARGET_MS;

  protected readonly s = this.feed.summary;
  protected readonly head = computed(() => {
    const s = this.s();
    return s ? headline(s) : null;
  });
  protected readonly alerts = computed(() =>
    (this.s()?.alerts ?? []).map((a) => ({ ...a, text: alertText(a) })),
  );
  protected readonly groups = computed(() => deviceGroups(this.feed.devices()));
  protected readonly scopeLabel = computed(() => {
    const s = this.s();
    if (!s) return '';
    const sites = new Set(this.feed.devices().map((d) => d.siteCode));
    return s.scope === 'all_sites'
      ? `All ${s.requestsBySite.length} sites`
      : `Site ${[...sites][0] ?? ''}`;
  });
  protected readonly dataAge = computed(() =>
    ago(secondsSince(this.iso(this.feed.fetchedAt()), this.now())),
  );

  /** Requests per minute (bars) and server errors (marks above them) over the last hour. */
  protected readonly traffic = computed(() => {
    const minutes = this.s()?.minutes ?? [];
    const max = niceMax(Math.max(0, ...minutes.map((m) => m.requests)));
    const bars = barGeometry(
      minutes.map((m) => m.requests),
      W,
      H,
      max,
    );
    return {
      max,
      bars: bars.map((b, i) => ({ ...b, errors: minutes[i].errors })),
      total: minutes.reduce((n, m) => n + m.requests, 0),
      errors: minutes.reduce((n, m) => n + m.errors, 0),
      peak: Math.max(0, ...minutes.map((m) => m.requests)),
    };
  });

  /** p95 per minute against the two targets; the scale always shows both target lines. */
  protected readonly latency = computed(() => {
    const minutes = this.s()?.minutes ?? [];
    const values = minutes.flatMap((m) => [m.writeP95Ms ?? 0, m.readP95Ms ?? 0]);
    const max = niceMax(Math.max(READ_TARGET_MS * 1.15, ...values));
    const y = (ms: number) => Math.round(H - (ms / max) * H);
    return {
      max,
      write: linePath(
        minutes.map((m) => m.writeP95Ms),
        W,
        H,
        max,
      ),
      read: linePath(
        minutes.map((m) => m.readP95Ms),
        W,
        H,
        max,
      ),
      writeTargetY: y(WRITE_TARGET_MS),
      readTargetY: y(READ_TARGET_MS),
      overWrite: minutes.filter((m) => (m.writeP95Ms ?? 0) > WRITE_TARGET_MS).length,
      overRead: minutes.filter((m) => (m.readP95Ms ?? 0) > READ_TARGET_MS).length,
    };
  });

  protected readonly bySite = computed(() => {
    const sites = this.s()?.requestsBySite ?? [];
    const max = Math.max(1, ...sites.map((x) => x.last15m));
    return sites.map((x) => ({ ...x, pct: Math.round((x.last15m / max) * 100) }));
  });

  protected readonly perMinute = computed(() =>
    Math.round((this.s()?.requestsPerSecond ?? 0) * 60),
  );
  protected readonly systemState = computed(() => {
    const h = this.s()?.health;
    if (!h) return 'ok';
    if (
      h.database === 'down' ||
      h.auditLog.status === 'broken' ||
      h.liveUpdates.status === 'stopped'
    )
      return 'down';
    // Lagging or not reporting: a warning, never "fine" (fail safe).
    return h.liveUpdates.status === 'ok' && h.auditLog.status === 'ok' ? 'ok' : 'over';
  });
  protected readonly systemWord = computed(() => {
    const h = this.s()?.health;
    if (!h) return '';
    if (h.database === 'down') return 'Database down';
    if (h.auditLog.status === 'broken') return 'Audit log changed';
    if (h.liveUpdates.status === 'ok' && h.auditLog.status !== 'ok') return 'Audit unchecked';
    return (
      {
        ok: 'OK',
        lagging: 'Updates behind',
        stopped: 'Updates stopped',
        unknown: 'Not reporting',
      }[h.liveUpdates.status] ?? 'Check'
    );
  });
  protected readonly deviceCounts = computed(() => {
    const g = this.groups();
    const action = g.active.filter((d) => displayStatus(d) !== 'ok').length;
    return `${g.active.length} reporting${action ? ` · ${action} to check` : ''}`;
  });
  protected readonly kindLabel = kindLabel;
  protected readonly ago = ago;

  constructor() {
    this.feed.start();
    const tick = setInterval(() => this.now.set(Date.now()), 1_000);
    inject(DestroyRef).onDestroy(() => {
      this.feed.stop();
      clearInterval(tick);
    });
  }

  protected seen(d: OpsDevice): string {
    return ago(secondsSince(d.lastSeenAt, this.now()));
  }

  protected unsent(d: OpsDevice): string {
    return unsentText(d, this.now());
  }

  protected storageWord(d: OpsDevice): string {
    return d.storagePersisted === true
      ? 'Protected'
      : d.storagePersisted === false
        ? 'Not protected'
        : 'Not needed';
  }

  protected status(d: OpsDevice): string {
    return displayStatus(d);
  }

  protected statusWord(d: OpsDevice): string {
    switch (displayStatus(d)) {
      case 'alert':
        return 'Needs action';
      case 'unsent':
        return 'Sending';
      case 'storage':
        return 'Check storage';
      case 'ok':
        return 'OK';
      default:
        return 'Check';
    }
  }

  private iso(ms: number | null): string | null {
    return ms === null ? null : new Date(ms).toISOString();
  }
}
