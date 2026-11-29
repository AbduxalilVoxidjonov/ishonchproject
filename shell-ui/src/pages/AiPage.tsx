import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { AlertTriangle, ArrowUp, BookOpen, Database, Loader2, RotateCcw, Sparkles, Wrench } from 'lucide-react';
import { bridge } from '../lib/bridge';
import type { AssistantReply, AssistantToolCall, BaseInfo, Integrations } from '../lib/types';
import { Markdown } from '../components/Markdown';
import { Button, Card, cx } from '../components/ui';

interface Msg { role: 'user' | 'assistant' | 'error'; text: string; tools?: AssistantToolCall[] }

const toolNames: Record<string, string> = {
  trial_balance: 'ОСВ', daily_cash: 'Kassa/bank kunma-kun', debts: 'Qarzlar', list_1c_objects: '1C obyektlari',
  query_1c: '1C so\'rov', search_knowledge: 'Bilimlar bazasi', report: 'Hisobot', check_base: 'Baza tekshiruvi', party_statement: 'Akt sverka',
};

function toolLabel(t: AssistantToolCall) {
  let detail = '';
  try {
    const a = JSON.parse(t.input) as Record<string, string>;
    detail = [a.kind, a.party, a.account, a.from && a.to ? `${a.from} — ${a.to}` : a.date, a.query ?? a.object].filter(Boolean).join(' · ');
  } catch { /* kirish JSON emas */ }
  return `${toolNames[t.name] ?? t.name}${detail ? ': ' + detail : ''}`;
}

const suggestions = [
  'O\'tgan oy ОСВ ni tahlil qil: balans to\'g\'rimi, qaysi hisoblarda katta aylanma?',
  'Bugungi holatga kimga qancha qarzmiz va kimdan qancha olishimiz kerak?',
  'Shu oy kassada manfiy qoldiqli kunlar bormi?',
  'Bazani tekshir: bugungi holatda qanday xatolar bor?',
  'Qaysi xaridorlarning qarzi 90 kundan oshgan?',
  'Реализация товаров hujjati qanday o\'tkaziladi va qanday provodka beradi?',
];

const newId = () => 'c-' + Math.random().toString(36).slice(2, 10);

export function AiPage({ active, selected, onOpenSettings }: { active: boolean; selected: BaseInfo | null; onOpenSettings: () => void }) {
  const [integrations, setIntegrations] = useState<Integrations | null>(null);
  const [messages, setMessages] = useState<Msg[]>([]);
  const [input, setInput] = useState('');
  const [busy, setBusy] = useState(false);
  const [conversation, setConversation] = useState(newId);
  const listRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLTextAreaElement>(null);

  // Sahifa ko'ringanda sozlamalar qayta o'qiladi (kalit yoki bilimlar papkasi o'zgargan, baza yuklangan bo'lishi mumkin)
  useEffect(() => {
    if (active) bridge.call<Integrations>('settings.get').then(setIntegrations).catch(() => setIntegrations(null));
  }, [active]);
  // Baza almashsa — yangi suhbat (kontekst boshqa firma)
  useEffect(() => { setMessages([]); setConversation(newId()); }, [selected?.id]);
  useEffect(() => { listRef.current?.scrollTo({ top: listRef.current.scrollHeight, behavior: 'smooth' }); }, [messages, busy]);
  useEffect(() => { if (active) inputRef.current?.focus(); }, [active]);

  const send = async (text: string) => {
    const q = text.trim();
    if (!q || busy) return;
    setInput('');
    setMessages((m) => [...m, { role: 'user', text: q }]);
    setBusy(true);
    try {
      const r = await bridge.call<AssistantReply>('ai.ask', { ...(selected ? { id: selected.id } : {}), conversation, message: q });
      setMessages((m) => [...m, { role: 'assistant', text: r.text, tools: r.toolCalls }]);
    } catch (e) {
      setMessages((m) => [...m, { role: 'error', text: e instanceof Error ? e.message : String(e) }]);
    } finally {
      setBusy(false);
      inputRef.current?.focus();
    }
  };

  const reset = () => {
    void bridge.call('ai.reset', { conversation }).catch(() => undefined);
    setConversation(newId());
    setMessages([]);
    inputRef.current?.focus();
  };

  const onKey = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); void send(input); }
  };

  if (integrations && !integrations.aiConfigured) {
    return (
      <div className="mx-auto max-w-2xl pt-10">
        <Card className="p-8 text-center">
          <Sparkles className="mx-auto h-8 w-8 text-brand-500" />
          <h1 className="mt-3 text-lg font-semibold text-slate-900 dark:text-white">AI yordamchi</h1>
          <p className="mt-2 text-sm text-slate-500">
            1C ma'lumotlari (ОСВ, kassa, qarzlar) va bilimlar bazasi bo'yicha savollarga javob beradi. Faqat o'qiydi — 1C ga hech narsa yozmaydi.
            Ishlashi uchun Anthropic (Claude) API kaliti kerak.
          </p>
          <Button variant="primary" className="mt-5" onClick={onOpenSettings}>Kalitni kiritish</Button>
        </Card>
      </div>
    );
  }

  return (
    <div className="mx-auto flex h-full max-w-4xl flex-col">
      <div className="mb-3 flex items-center gap-3">
        <Sparkles className="h-5 w-5 text-brand-600" />
        <div className="min-w-0">
          <h1 className="text-lg font-semibold text-slate-900 dark:text-white">AI yordamchi</h1>
          <p className="truncate text-xs text-slate-500">
            {selected ? <><Database className="mr-1 inline h-3 w-3" />{selected.firm} · {selected.db}</> : 'Baza tanlanmagan — faqat umumiy savollar'}
            {integrations && (
              <span className="ml-2"><BookOpen className="mr-1 inline h-3 w-3" />
                {integrations.knowledgeFiles > 0 ? `${integrations.knowledgeFiles} ta bilim fayli`
                  : integrations.knowledgePath ? 'bilimlar bazasi yuklanmoqda…' : 'bilimlar bazasi ulanmagan'}
              </span>
            )}
          </p>
        </div>
        <Button icon={RotateCcw} variant="ghost" className="ml-auto" onClick={reset} disabled={busy || messages.length === 0}>Yangi suhbat</Button>
      </div>

      <Card className="flex min-h-0 flex-1 flex-col overflow-hidden">
        <div ref={listRef} className="min-h-0 flex-1 space-y-4 overflow-y-auto p-4">
          {messages.length === 0 && !busy && (
            <div className="mx-auto max-w-xl pt-6 text-center">
              <p className="text-sm text-slate-500">Savol bering yoki namunadan tanlang. Raqamlar 1C dan olinadi, taxmin qilinmaydi.</p>
              <div className="mt-4 grid gap-2">
                {suggestions.map((s) => (
                  <button key={s} onClick={() => void send(s)}
                    className="rounded-lg border border-slate-200 px-3 py-2 text-left text-sm text-slate-700 hover:border-brand-300 hover:bg-brand-50 dark:border-slate-700 dark:text-slate-200 dark:hover:bg-brand-500/10">
                    {s}
                  </button>
                ))}
              </div>
            </div>
          )}
          {messages.map((m, i) => (
            <div key={i} className={cx('flex', m.role === 'user' ? 'justify-end' : 'justify-start')}>
              <div className={cx('max-w-[85%] rounded-2xl px-4 py-2.5 text-sm',
                m.role === 'user' ? 'bg-brand-600 text-white'
                  : m.role === 'error' ? 'border border-red-200 bg-red-50 text-red-800 dark:border-red-500/30 dark:bg-red-950/50 dark:text-red-200'
                    : 'bg-slate-100 text-slate-800 dark:bg-slate-800 dark:text-slate-100')}>
                {m.role === 'assistant' && m.tools && m.tools.length > 0 && (
                  <div className="mb-2 flex flex-wrap gap-1.5">
                    {m.tools.map((t, j) => (
                      <span key={j} title={t.error ?? t.input}
                        className={cx('inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11px]',
                          t.isError ? 'bg-amber-100 text-amber-800 dark:bg-amber-500/20 dark:text-amber-300' : 'bg-white text-slate-600 dark:bg-slate-900 dark:text-slate-300')}>
                        {t.isError ? <AlertTriangle className="h-3 w-3" /> : <Wrench className="h-3 w-3" />}{toolLabel(t)}
                      </span>
                    ))}
                  </div>
                )}
                {m.role === 'assistant' ? <Markdown text={m.text} /> : <p className="whitespace-pre-wrap">{m.text}</p>}
              </div>
            </div>
          ))}
          {busy && (
            <div className="flex items-center gap-2 text-sm text-slate-500"><Loader2 className="h-4 w-4 animate-spin" /> 1C ma'lumotlari olinmoqda va tahlil qilinmoqda…</div>
          )}
        </div>
        <div className="border-t border-slate-200 p-3 dark:border-slate-800">
          <div className="flex items-end gap-2">
            <textarea
              ref={inputRef}
              value={input}
              onChange={(e) => setInput(e.target.value)}
              onKeyDown={onKey}
              rows={Math.min(5, Math.max(1, input.split('\n').length))}
              maxLength={8000}
              placeholder="Savol yozing… (Enter — yuborish, Shift+Enter — yangi qator)"
              className="min-h-[40px] flex-1 resize-none rounded-xl border border-slate-200 bg-white px-3 py-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:focus:ring-brand-500/20"
            />
            <button onClick={() => void send(input)} disabled={busy || !input.trim()} title="Yuborish"
              className="grid h-10 w-10 place-items-center rounded-xl bg-brand-600 text-white hover:bg-brand-700 disabled:bg-brand-300 dark:disabled:bg-brand-900">
              {busy ? <Loader2 className="h-4 w-4 animate-spin" /> : <ArrowUp className="h-4 w-4" />}
            </button>
          </div>
          <p className="mt-1.5 text-[11px] text-slate-400">AI xato qilishi mumkin — muhim raqamlarni Hisobotlar bo'limida tekshiring. 1C ga hech narsa yozilmaydi.</p>
        </div>
      </Card>
    </div>
  );
}
