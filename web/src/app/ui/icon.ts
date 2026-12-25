import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Renderer2,
  effect,
  inject,
  input,
} from '@angular/core';
import {
  Square,
  Activity,
  ArrowDown,
  ArrowLeft,
  ArrowUp,
  Bed,
  BookOpen,
  ChartColumn,
  ChartNoAxesGantt,
  Check,
  ChevronRight,
  ClipboardList,
  ClipboardPlus,
  Clock,
  Columns3,
  Database,
  Delete,
  Eye,
  EyeOff,
  FileText,
  Gauge,
  GraduationCap,
  HeartPulse,
  type IconNode,
  Info,
  KeyRound,
  Keyboard,
  Lock,
  Megaphone,
  Mic,
  Minus,
  Monitor,
  Plus,
  Printer,
  RefreshCw,
  Search,
  ShieldCheck,
  SlidersHorizontal,
  Stethoscope,
  Table,
  Timer,
  TriangleAlert,
  UserPlus,
  Users,
  Wifi,
  WifiOff,
  X,
} from 'lucide';

/** Line icons: Lucide (ISC), one family, chosen for clinical sense (docs/design/DESIGN.md §Icons). */
const LINE = {
  check: Check,
  alert: TriangleAlert,
  search: Search,
  chevron: ChevronRight,
  arrowUp: ArrowUp,
  arrowDown: ArrowDown,
  arrowLeft: ArrowLeft,
  sync: RefreshCw,
  clock: Clock,
  close: X,
  mic: Mic,
  stop: Square,
  table: Table,
  columns: Columns3,
  rules: SlidersHorizontal,
  activity: Activity,
  bed: Bed,
  book: BookOpen,
  call: Megaphone,
  chart: ChartColumn,
  intervals: ChartNoAxesGantt,
  database: Database,
  handover: ClipboardList,
  register: ClipboardPlus,
  backspace: Delete,
  eye: Eye,
  eyeOff: EyeOff,
  paper: FileText,
  gauge: Gauge,
  training: GraduationCap,
  pulse: HeartPulse,
  info: Info,
  key: KeyRound,
  keyboard: Keyboard,
  lock: Lock,
  minus: Minus,
  plus: Plus,
  monitor: Monitor,
  printer: Printer,
  shield: ShieldCheck,
  stethoscope: Stethoscope,
  timer: Timer,
  userPlus: UserPlus,
  users: Users,
  wifi: Wifi,
  wifiOff: WifiOff,
} satisfies Record<string, IconNode>;

/** The zone shapes (ADR 0019): the kit's own filled glyphs, so a zone never depends on an icon library's drawing. */
const SHAPES = {
  triangle: [['path', { d: 'M12 3 22.5 21h-21z' }]],
  circle: [['circle', { cx: '12', cy: '12', r: '10' }]],
  square: [['rect', { x: '2.5', y: '2.5', width: '19', height: '19', rx: '1' }]],
  cross: [
    [
      'path',
      {
        d: 'M4.5 2 12 9.5 19.5 2 22 4.5 14.5 12 22 19.5 19.5 22 12 14.5 4.5 22 2 19.5 9.5 12 2 4.5z',
      },
    ],
  ],
} satisfies Record<string, IconNode>;

export type IconName = keyof typeof LINE | keyof typeof SHAPES;

const SVG_NS = 'http://www.w3.org/2000/svg';

/**
 * The kit's inline icons, decorative only: the words next to them carry the meaning, so the host is `aria-hidden`.
 * Use as `<svg thIcon="alert"></svg>`; size comes from CSS (`.th-icon` is 20 px, buttons size theirs to the text).
 */
@Component({
  // An attribute on <svg>: an SVG child must itself be an <svg> element, so the selector cannot be a th- element.
  // eslint-disable-next-line @angular-eslint/component-selector
  selector: 'svg[thIcon]',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'th-icon',
    viewBox: '0 0 24 24',
    'aria-hidden': 'true',
    focusable: 'false',
    '[attr.fill]': "filled() ? 'currentColor' : 'none'",
    '[attr.stroke]': "filled() ? null : 'currentColor'",
    '[attr.stroke-width]': 'filled() ? null : 1.75',
    '[attr.stroke-linecap]': "filled() ? null : 'round'",
    '[attr.stroke-linejoin]': "filled() ? null : 'round'",
  },
  template: '',
})
export class Icon {
  readonly thIcon = input.required<IconName>();
  readonly #host = inject<ElementRef<SVGSVGElement>>(ElementRef).nativeElement;
  readonly #render = inject(Renderer2);

  constructor() {
    effect(() => {
      const name = this.thIcon();
      const nodes: IconNode =
        (SHAPES as Record<string, IconNode>)[name] ??
        (LINE as Record<string, IconNode>)[name] ??
        [];
      for (const child of [...this.#host.childNodes]) this.#render.removeChild(this.#host, child);
      for (const [tag, attrs] of nodes) {
        const el = this.#render.createElement(tag, SVG_NS) as SVGElement;
        for (const [k, v] of Object.entries(attrs)) this.#render.setAttribute(el, k, String(v));
        this.#render.appendChild(this.#host, el);
      }
    });
  }

  protected filled(): boolean {
    return this.thIcon() in SHAPES;
  }
}
