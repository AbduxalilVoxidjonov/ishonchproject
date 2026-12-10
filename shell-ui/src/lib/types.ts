// C# tomonidagi Shell/ShellProtocol.cs bilan bir xil bo'lishi shart (JSON, camelCase).

export interface BaseInfo {
  id: number;
  no: number | null;
  firm: string;
  inn: string;
  accountant: string;
  db: string;
  server: string;
  sector: string;
  url: string;
  /** Qadalgan tartibdagi o'rni (0 — eng tepada), qadalmagan bo'lsa null. */
  pinOrder: number | null;
}

export interface UpdateStatus {
  checking: boolean;
  /** Yangi versiya haqida matn (null — yangilanish yo'q). */
  banner: string | null;
  /** Yangilash paroli saqlangan (parolning o'zi sahifaga kelmaydi). */
  hasToken?: boolean;
}

export interface AppInfo {
  name: string;
  version: string;
  supportPhone: string;
  supportTelegram: string;
  dataFolder: string;
  /** "windows" yoki "mac": macOS da Windows ga xos bo'limlar ko'rsatilmaydi. */
  platform: 'windows' | 'mac';
  /** To'liq ko'rinish (sinov nusxasi). false — reliz ko'rinishi: faqat bazalar, E-POS cheklari, sotilmaydigan kodlar, qisqa sozlamalar. */
  full?: boolean;
}

export interface ShellState {
  app: AppInfo;
  bases: BaseInfo[];
  selectedId: number | null;
  update: UpdateStatus;
}

/** Tanlangan baza bilan bajariladigan amallar (C#: ShellProtocol.BaseActions). */
export type BaseAction =
  | 'oneC'
  | 'soliq'
  | 'marking'
  | 'unmarked'
  | 'doverennost'
  | 'debtor'
  | 'material'
  | 'u4790'
  | 'markCheck';

/** Bazaga bog'liq bo'lmagan bo'limlar (C#: ShellProtocol.AppTargets). */
export type AppTarget =
  | 'soliq'
  | 'markCheck'
  | 'batchDebtor'
  | 'elektr'
  | 'crm'
  | 'didox'
  | 'cheklar'
  | 'soliqCabinet'
  | 'ijara'
  | 'unmarkedCom'
  | 'markedCom';

/** Yordam amallari (C#: ShellProtocol.HelpActions). */
export type HelpAction = 'copyPhone' | 'telegram' | 'problemLog' | 'dataFolder' | 'updateSettings' | 'about';

export type FilterColumn = 'no' | 'firm' | 'inn' | 'accountant' | 'db';

export interface ColumnFilter {
  column: FilterColumn;
  value: string;
}

/** Hisobot turlari (C#: ShellProtocol.ReportKinds → IshonchCore.Reports.AccountingReports). */
export type ReportKind = 'trialBalance' | 'accountAnalysis' | 'cash' | 'bank' | 'debts' | 'aging' | 'sales' | 'stock' | 'fixedAssets';

export interface ReportColumn {
  key: string;
  title: string;
  kind: 'text' | 'money' | 'date';
}

export type ReportRow = Record<string, string | number | boolean | null> & { _tone?: 'warn'; _line?: number; _ready?: boolean };

/** C#: IshonchCore.Reports.ReportTable */
export interface ReportTable {
  title: string;
  subtitle: string;
  columns: ReportColumn[];
  rows: ReportRow[];
  totals: ReportRow | null;
  notes: string[];
}

/** C#: Shell.OneCInfoDto — parolning o'zi hech qachon kelmaydi. */
export interface OneCInfo {
  oDataUrl: string;
  user: string;
  hasPassword: boolean;
  remembered: boolean;
  canRemember: boolean;
  /** auto — avval COM, ishlamasa OData (login yo'q bo'lsa — 1C oynasi); com; odata; web — ochiq 1C veb-oynasi orqali. */
  mode: OneCMode;
  comServer: string;
  comBase: string;
  /** Kompyuterdagi 1C platformasi va COM holati (matn). */
  comStatus: string;
}

/** C#: ShellProtocol.OneCModes */
export type OneCMode = 'auto' | 'com' | 'odata' | 'web';

export interface KeyPasswordInfo {
  serial: string;
  title: string;
  file: string;
  expired: boolean;
  hasPassword: boolean;
  /** «Doim ishlatiladi»: olingan bo'lsa kalit dasturning boshqa joylarida ko'rinmaydi. */
  active: boolean;
}

export interface KeyPasswords {
  keys: KeyPasswordInfo[];
  error: string;
}

export interface OneCTest {
  ok: boolean;
  message: string;
  objects: number;
}

/** C#: Shell.IntegrationsDto — kalit va tokenning o'zi hech qachon kelmaydi. */
export interface Integrations {
  aiConfigured: boolean;
  knowledgePath: string;
  knowledgeFiles: number;
  telegramConfigured: boolean;
  telegramChatId: string;
  /** «1C ga yozishga ruxsat» — o'chiq bo'lsa 1C ga hech narsa yozilmaydi. */
  allowWrite: boolean;
  /** Kunlik Telegram dayjesti vaqti «HH:mm» ("" — o'chiq). */
  digestTime: string;
  digestWeekdaysOnly: boolean;
}

/** C#: ShellProtocol.DocFormats */
export type DocFormat = 'docx' | 'xlsx';

export type CheckLevel = 'error' | 'warn' | 'info' | 'ok';

/** C#: IshonchCore.Checks.CheckItem */
export interface CheckItem {
  key: string;
  level: CheckLevel;
  title: string;
  detail: string;
  columns: string[] | null;
  rows: string[][] | null;
}

/** C#: IshonchCore.Checks.CheckKpis */
export interface CheckKpis {
  cash: number;
  bank: number;
  receivables: number;
  payables: number;
  tax: number;
}

/** C#: IshonchCore.Planner.Reminder */
export interface Reminder {
  id: string;
  title: string;
  repeat: 'monthly' | 'quarterly' | 'yearly' | 'once';
  day: number;
  month: number;
  date: string | null;
  shiftWeekend: boolean;
  notifyDaysBefore: number;
  note: string;
}

export interface UpcomingReminder {
  id: string;
  title: string;
  due: string;
  daysLeft: number;
  note: string;
}

/** C#: Shell.RemindersDto */
export interface RemindersState {
  all: Reminder[];
  upcoming: UpcomingReminder[];
}

/** C#: IshonchCore.Planner.CurrencyRate */
export interface CurrencyRate {
  code: string;
  name: string;
  rate: number;
  diff: number;
  date: string;
}

/** C#: IshonchCore.Checks.CheckReport */
export interface CheckReport {
  date: string;
  source: string;
  chart: string;
  items: CheckItem[];
  moneyBalance: number;
  kpis: CheckKpis | null;
  errors: number;
  warnings: number;
  topIssue: string;
}

/** C#: IshonchCore.Checks.BatchCheckRow — status: error | warn | ok | failed */
export interface BatchCheckRow {
  id: string;
  firm: string;
  status: 'error' | 'warn' | 'ok' | 'failed';
  errors: number;
  warnings: number;
  topIssue: string;
  money: number | null;
  error: string | null;
  seconds: number;
}

/** C#: Shell.BatchInfoDto */
export interface BatchInfo {
  total: number;
  ready: number;
  running: boolean;
  lastDate: string | null;
  lastRows: BatchCheckRow[];
}

/** C#: Shell.SavedFileDto */
export interface SavedFile {
  path: string;
  name: string;
  sentToTelegram: boolean;
}

/** C#: IshonchCore.Audit.JournalEntry */
export interface JournalEntry {
  time: string;
  kind: string;
  base: string;
  title: string;
  status: string;
  detail: string;
}

/** C#: IshonchCore.Ai.AssistantToolCall */
export interface AssistantToolCall {
  name: string;
  input: string;
  isError: boolean;
  error: string | null;
}

/** C#: IshonchCore.Ai.AssistantReply */
export interface AssistantReply {
  text: string;
  toolCalls: AssistantToolCall[];
  stopReason: string;
  inputTokens: number;
  outputTokens: number;
}

export interface TelegramTest {
  ok: boolean;
  message: string;
}

/** C#: Shell.UnsellableDto */
/** C#: ShellProtocol.EposItemDto — chek qatori (summalar so'mda). */
export interface EposItem {
  name: string;
  classCode: string;
  qty: number;
  sum: number;
  vatPercent: number;
  vat: number;
  label: string;
}

/** C#: ShellProtocol.EposReceiptDto — E-POS orqali yaratilgan fiskal chek. */
export interface EposReceipt {
  id: string;
  kind: 'sale' | 'refund';
  time: string;
  firm: string;
  inn: string;
  db: string;
  module: string;
  terminalId: string;
  receiptSeq: string;
  fiscalSign: string;
  fiscalTime: string;
  qrUrl: string;
  total: number;
  cash: number;
  card: number;
  items: EposItem[];
  refundOf: string | null;
  refundedBy: string | null;
  legacy: boolean;
  /** "ishonch" — dastur sotgan; "communicator" — Communicator bazasidan yuklangan (1C, Communicator oynasi). */
  source: 'ishonch' | 'communicator';
  /** 1C hujjati («1C-…»). */
  externalId: string;
}

export interface UnsellableCode {
  code: string;
  firm: string;
  inn: string;
  db: string;
  warehouse: string;
  name: string;
  product: string;
  reason: string;
  time: string;
}

/** C#: Shell.McpInfoDto — AI ilovalari (Claude Desktop va h.k.) ulanishi. */
export interface McpInfo {
  running: boolean;
  claudeInstalled: boolean;
  claudeConnected: boolean;
  manualConfig: string;
  readyBases: number;
}
