import { useEffect, useState } from 'react';
import { BookOpen, Bot, ClipboardCopy, KeyRound, Loader2, PenLine, Send, Sparkles } from 'lucide-react';
import { bridge } from '../lib/bridge';
import type { Integrations, McpInfo, TelegramTest } from '../lib/types';
import { Button, Card, cx } from './ui';

const inputCls =
  'h-9 w-full rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:focus:ring-brand-500/20';

type Status = { tone: 'ok' | 'error'; text: string } | null;

function StatusLine({ s }: { s: Status }) {
  if (!s) return null;
  return <p className={cx('mt-2 text-sm', s.tone === 'ok' ? 'text-emerald-700 dark:text-emerald-400' : 'text-red-700 dark:text-red-400')}>{s.text}</p>;
}

/** «Yordam va sozlamalar» dagi AI va Telegram kartalari. Kalit/token kiritiladi, lekin hech qachon qaytib ko'rsatilmaydi. */
export function IntegrationsCards() {
  const [info, setInfo] = useState<Integrations | null>(null);
  const [apiKey, setApiKey] = useState('');
  const [path, setPath] = useState('');
  const [token, setToken] = useState('');
  const [chat, setChat] = useState('');
  const [busy, setBusy] = useState<string | null>(null);
  const [aiStatus, setAiStatus] = useState<Status>(null);
  const [tgStatus, setTgStatus] = useState<Status>(null);

  useEffect(() => {
    bridge.call<Integrations>('settings.get').then((i) => { setInfo(i); setPath(i.knowledgePath); setChat(i.telegramChatId); }).catch(() => undefined);
  }, []);

  const run = async (what: string, f: () => Promise<void>, setStatus: (s: Status) => void) => {
    setBusy(what);
    setStatus(null);
    try { await f(); } catch (e) { setStatus({ tone: 'error', text: e instanceof Error ? e.message : String(e) }); } finally { setBusy(null); }
  };

  const saveAi = () => run('ai', async () => {
    const i = await bridge.call<Integrations>('ai.save', { ...(apiKey ? { apiKey } : {}), knowledgePath: path });
    setInfo(i);
    setApiKey('');
    setAiStatus({ tone: 'ok', text: `Saqlandi.${i.knowledgeFiles ? ` Bilimlar bazasi: ${i.knowledgeFiles} fayl.` : ''}` });
  }, setAiStatus);

  const saveTg = (test: boolean) => run('tg', async () => {
    const i = await bridge.call<Integrations>('telegram.save', { ...(token ? { token } : {}), chatId: chat });
    setInfo(i);
    setToken('');
    if (test) {
      const t = await bridge.call<TelegramTest>('telegram.test');
      setTgStatus({ tone: t.ok ? 'ok' : 'error', text: t.message });
    } else setTgStatus({ tone: 'ok', text: 'Saqlandi.' });
  }, setTgStatus);

  const [writeStatus, setWriteStatus] = useState<Status>(null);
  const [mcp, setMcp] = useState<McpInfo | null>(null);
  const [mcpStatus, setMcpStatus] = useState<Status>(null);
  useEffect(() => { bridge.call<McpInfo>('mcp.info').then(setMcp).catch(() => undefined); }, []);
  const [digestTime, setDigestTime] = useState('');
  const [weekdays, setWeekdays] = useState(true);
  const [digestStatus, setDigestStatus] = useState<Status>(null);
  useEffect(() => { if (info) { setDigestTime(info.digestTime); setWeekdays(info.digestWeekdaysOnly); } }, [info?.digestTime, info?.digestWeekdaysOnly]); // eslint-disable-line react-hooks/exhaustive-deps
  const saveDigest = (time: string) => run('digest', async () => {
    setInfo(await bridge.call<Integrations>('telegram.digest', { time, weekdaysOnly: weekdays }));
    setDigestStatus({ tone: 'ok', text: time ? `Har kuni soat ${time} da yuboriladi (dastur ochiq bo'lishi kerak).` : 'Kunlik dayjest o\'chirildi.' });
  }, setDigestStatus);
  const setWrite = (allow: boolean) => run('write', async () => {
    setInfo(await bridge.call<Integrations>('write.set', { allow }));
    setWriteStatus({ tone: 'ok', text: allow ? 'Yoqildi: bank importidan qoralama hujjatlar yaratish mumkin.' : 'O\'chirildi: 1C ga hech narsa yozilmaydi.' });
  }, setWriteStatus);

  return (
    <>
      <Card className="p-5">
        <h2 className="flex items-center gap-2 font-semibold text-slate-900 dark:text-white"><PenLine className="h-4 w-4 text-amber-500" /> 1C ga yozish</h2>
        <p className="mt-1 text-sm text-slate-500">
          O'chiq bo'lsa dastur 1C ni faqat o'qiydi (hisobotlar, tekshiruv, akt sverka). Yoqilsa — bank importidan o'tkazilmagan (qoralama) hujjatlar
          yaratish mumkin; har yozuvdan oldin tasdiq so'raladi va «Tarix» ga yoziladi.
        </p>
        <label className="mt-3 flex items-center gap-3 text-sm text-slate-700 dark:text-slate-200">
          <input type="checkbox" checked={!!info?.allowWrite} disabled={!info || busy !== null} onChange={(e) => void setWrite(e.target.checked)}
            className="h-4 w-4 accent-brand-600" />
          1C ga yozishga ruxsat (shu kompyuterda)
        </label>
        <StatusLine s={writeStatus} />
      </Card>

      <Card className="p-5">
        <h2 className="flex items-center gap-2 font-semibold text-slate-900 dark:text-white"><Sparkles className="h-4 w-4 text-brand-600" /> AI yordamchi</h2>
        <p className="mt-1 text-sm text-slate-500">Claude (Anthropic) API kaliti va bilimlar bazasi. Kalit shu Windows foydalanuvchisiga shifrlangan holda saqlanadi.</p>
        <label className="mt-3 block text-sm">
          <span className="mb-1 flex items-center gap-1 text-xs font-medium text-slate-500"><KeyRound className="h-3 w-3" /> API kaliti {info?.aiConfigured && <span className="text-emerald-600">(saqlangan)</span>}</span>
          <input type="password" value={apiKey} onChange={(e) => setApiKey(e.target.value)} autoComplete="off" className={inputCls}
            placeholder={info?.aiConfigured ? '•••••• (o\'zgartirish uchun yangisini kiriting)' : 'sk-ant-…'} />
        </label>
        <label className="mt-3 block text-sm">
          <span className="mb-1 flex items-center gap-1 text-xs font-medium text-slate-500"><BookOpen className="h-3 w-3" /> Bilimlar bazasi papkasi (Obsidian vault)</span>
          <input value={path} onChange={(e) => setPath(e.target.value)} className={inputCls} placeholder="C:\Users\…\Obsidian\1c" />
        </label>
        <div className="mt-4 flex gap-2">
          <Button variant="primary" icon={busy === 'ai' ? Loader2 : undefined} onClick={() => void saveAi()} disabled={busy !== null}>Saqlash</Button>
          {info?.aiConfigured && <Button onClick={() => void run('ai', async () => { setInfo(await bridge.call<Integrations>('ai.save', { apiKey: '' })); setAiStatus({ tone: 'ok', text: 'Kalit o\'chirildi.' }); }, setAiStatus)}>Kalitni o'chirish</Button>}
        </div>
        <StatusLine s={aiStatus} />
      </Card>

      <Card className="p-5">
        <h2 className="flex items-center gap-2 font-semibold text-slate-900 dark:text-white"><Bot className="h-4 w-4 text-violet-500" /> AI ilovalarini ulash (MCP)</h2>
        <p className="mt-1 text-sm text-slate-500">
          Claude Desktop, Cursor va boshqa AI ilovalari Ishonch vositalaridan (hisobotlar, tekshiruv, akt sverka, 1C o'qish) foydalanadi —
          API kaliti kerak emas, o'z obunangiz ishlatiladi. Faqat o'qiydi; Ishonch ochiq bo'lishi kerak. {mcp ? `${mcp.readyBases} ta bazada 1C login saqlangan.` : ''}
        </p>
        <div className="mt-3 flex flex-wrap gap-2">
          <Button variant="primary" icon={busy === 'mcp' ? Loader2 : Bot} disabled={busy !== null || !mcp?.claudeInstalled}
            title={mcp?.claudeInstalled ? '' : 'Claude Desktop o\'rnatilmagan'}
            onClick={() => void run('mcp', async () => {
              const r = await bridge.call<TelegramTest>('mcp.connectClaude');
              setMcpStatus({ tone: 'ok', text: r.message });
              setMcp(await bridge.call<McpInfo>('mcp.info'));
            }, setMcpStatus)}>
            {mcp?.claudeConnected ? 'Claude Desktop — qayta ulash' : 'Claude Desktop ga ulash'}
          </Button>
          {mcp && (
            <Button icon={ClipboardCopy} onClick={() => void bridge.call('clipboard.copy', { text: mcp.manualConfig }).then(() => setMcpStatus({ tone: 'ok', text: 'Sozlama nusxalandi — AI ilovasining MCP sozlamasiga qo\'ying.' }))}>
              Boshqa ilova uchun sozlama
            </Button>
          )}
        </div>
        {mcp && <p className="mt-2 text-xs text-slate-400">{mcp.running ? 'MCP server ishlayapti.' : 'MCP server ishlamayapti.'} {mcp.claudeConnected ? 'Claude Desktop ga ulangan.' : ''}</p>}
        <StatusLine s={mcpStatus} />
      </Card>

      <Card className="p-5">
        <h2 className="flex items-center gap-2 font-semibold text-slate-900 dark:text-white"><Send className="h-4 w-4 text-sky-500" /> Telegram</h2>
        <p className="mt-1 text-sm text-slate-500">Hisobotlarni Telegramga yuborish. Botni @BotFather da yarating, unga /start yozing yoki guruhga qo'shing.</p>
        <label className="mt-3 block text-sm">
          <span className="mb-1 block text-xs font-medium text-slate-500">Bot tokeni {info?.telegramConfigured && <span className="text-emerald-600">(saqlangan)</span>}</span>
          <input type="password" value={token} onChange={(e) => setToken(e.target.value)} autoComplete="off" className={inputCls}
            placeholder={info?.telegramConfigured ? '•••••• (o\'zgartirish uchun yangisini kiriting)' : '123456789:AA…'} />
        </label>
        <label className="mt-3 block text-sm">
          <span className="mb-1 block text-xs font-medium text-slate-500">Chat ID (raqam yoki @kanal)</span>
          <input value={chat} onChange={(e) => setChat(e.target.value)} className={inputCls} placeholder="-1001234567890" />
        </label>
        <div className="mt-4 flex gap-2">
          <Button onClick={() => void saveTg(false)} disabled={busy !== null}>Saqlash</Button>
          <Button variant="primary" icon={busy === 'tg' ? Loader2 : Send} onClick={() => void saveTg(true)} disabled={busy !== null || !chat.trim() || (!token && !info?.telegramConfigured)}>
            Saqlash va sinov xabari
          </Button>
        </div>
        <StatusLine s={tgStatus} />

        <div className="mt-5 border-t border-slate-200 pt-4 dark:border-slate-800">
          <h3 className="text-sm font-semibold text-slate-900 dark:text-white">Kunlik dayjest</h3>
          <p className="mt-1 text-sm text-slate-500">Har kuni belgilangan soatda «Hamma firmalar» tekshiruvi bajariladi va natija (qisqa matn + Excel) shu chatga yuboriladi.</p>
          <div className="mt-3 flex flex-wrap items-center gap-3">
            <input type="time" value={digestTime} onChange={(e) => setDigestTime(e.target.value)} className={cx(inputCls, 'w-32 dark:[color-scheme:dark]')} />
            <label className="flex items-center gap-2 text-sm text-slate-600 dark:text-slate-300">
              <input type="checkbox" checked={weekdays} onChange={(e) => setWeekdays(e.target.checked)} className="h-4 w-4 accent-brand-600" /> Faqat ish kunlari
            </label>
            <Button onClick={() => void saveDigest(digestTime)} disabled={busy !== null || !info?.telegramConfigured || !digestTime}>Saqlash</Button>
            {info?.digestTime && <Button variant="ghost" onClick={() => void saveDigest('')} disabled={busy !== null}>O'chirish</Button>}
            <Button variant="ghost" icon={busy === 'digestNow' ? Loader2 : Send} disabled={busy !== null || !info?.telegramConfigured}
              onClick={() => void run('digestNow', async () => { const r = await bridge.call<TelegramTest>('telegram.digestNow'); setDigestStatus({ tone: r.ok ? 'ok' : 'error', text: r.message }); }, setDigestStatus)}>
              Hozir yuborish
            </Button>
          </div>
          <StatusLine s={digestStatus} />
        </div>
      </Card>
    </>
  );
}
