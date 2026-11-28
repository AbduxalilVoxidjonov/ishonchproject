import type { ReactNode } from 'react';

// AI javobi uchun kichik, xavfsiz markdown: sarlavha, ro'yxat, jadval, **qalin**, `kod`.
// HTML hech qachon ishlatilmaydi (dangerouslySetInnerHTML yo'q) — faqat React elementlari.

function inline(text: string, keyBase: string): ReactNode[] {
  const out: ReactNode[] = [];
  // **qalin**, `kod`, *kursiv* yoki _kursiv_ (so'z ichidagi _ — masalan search_knowledge — kursiv emas)
  const re = /(\*\*[^*]+\*\*|`[^`]+`|(?<![\w*])\*[^*\s][^*\n]*?\*(?![\w*])|(?<!\w)_[^_\s][^_\n]*?_(?!\w))/g;
  let last = 0;
  let m: RegExpExecArray | null;
  let i = 0;
  while ((m = re.exec(text))) {
    if (m.index > last) out.push(text.slice(last, m.index));
    const t = m[0];
    const key = `${keyBase}-${i++}`;
    out.push(t.startsWith('**')
      ? <strong key={key} className="font-semibold">{t.slice(2, -2)}</strong>
      : t.startsWith('`')
        ? <code key={key} className="rounded bg-slate-100 px-1 py-0.5 text-[0.9em] dark:bg-slate-800">{t.slice(1, -1)}</code>
        : <em key={key} className="italic text-slate-500 dark:text-slate-400">{t.slice(1, -1)}</em>);
    last = m.index + t.length;
  }
  if (last < text.length) out.push(text.slice(last));
  return out;
}

const isTableRow = (l: string) => /^\s*\|.*\|\s*$/.test(l);
const isSeparator = (l: string) => /^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$/.test(l);
const cells = (l: string) => l.trim().replace(/^\||\|$/g, '').split('|').map((c) => c.trim());

export function Markdown({ text }: { text: string }) {
  const lines = text.replace(/\r\n/g, '\n').split('\n');
  const blocks: ReactNode[] = [];
  let i = 0;
  while (i < lines.length) {
    const line = lines[i];
    if (line.trim() === '') { i++; continue; }

    const h = /^(#{1,4})\s+(.*)$/.exec(line);
    if (h) {
      blocks.push(<p key={i} className="mt-2 font-semibold text-slate-900 dark:text-white">{inline(h[2], `h${i}`)}</p>);
      i++;
      continue;
    }

    if (isTableRow(line) && i + 1 < lines.length && isSeparator(lines[i + 1])) {
      const head = cells(line);
      const rows: string[][] = [];
      i += 2;
      while (i < lines.length && isTableRow(lines[i])) rows.push(cells(lines[i++]));
      blocks.push(
        <div key={`t${i}`} className="my-1 overflow-x-auto">
          <table className="border-collapse text-sm">
            <thead><tr>{head.map((c, j) => <th key={j} className="border-b border-slate-300 px-2 py-1 text-left font-semibold dark:border-slate-600">{inline(c, `th${i}${j}`)}</th>)}</tr></thead>
            <tbody>{rows.map((r, ri) => (
              <tr key={ri}>{r.map((c, j) => (
                <td key={j} className={`border-b border-slate-100 px-2 py-1 dark:border-slate-800 ${/^[-\d\s,.]+$/.test(c) ? 'text-right tabular-nums' : ''}`}>{inline(c, `td${i}${ri}${j}`)}</td>
              ))}</tr>
            ))}</tbody>
          </table>
        </div>,
      );
      continue;
    }

    const bullet = /^\s*([-*•]|\d+[.)])\s+/;
    if (bullet.test(line)) {
      const ordered = /^\s*\d/.test(line);
      const items: string[] = [];
      while (i < lines.length && bullet.test(lines[i])) items.push(lines[i++].replace(bullet, ''));
      const Tag = ordered ? 'ol' : 'ul';
      blocks.push(
        <Tag key={`l${i}`} className={`my-1 space-y-0.5 pl-5 ${ordered ? 'list-decimal' : 'list-disc'}`}>
          {items.map((it, j) => <li key={j}>{inline(it, `li${i}${j}`)}</li>)}
        </Tag>,
      );
      continue;
    }

    const para: string[] = [];
    while (i < lines.length && lines[i].trim() !== '' && !bullet.test(lines[i]) && !/^#{1,4}\s/.test(lines[i]) && !isTableRow(lines[i])) para.push(lines[i++]);
    blocks.push(<p key={`p${i}`} className="my-1 whitespace-pre-wrap">{inline(para.join('\n'), `p${i}`)}</p>);
  }
  return <div className="leading-relaxed">{blocks}</div>;
}
