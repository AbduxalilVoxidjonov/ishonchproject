/**
 * Sozlamalar → «1C bazalari» da ulangan bazalar (id lar, shu kompyuterda). Yo'nalishlar tepasidagi baza tanlash ro'yxati
 * shulardan iborat. O'zgarganda 'ishonch:connected-bases' hodisasi yuboriladi — ochiq ro'yxat ham yangilanadi.
 */
const KEY = 'ishonch.settingsBases';
export const CONNECTED_EVENT = 'ishonch:connected-bases';

export function readConnected(): number[] {
  try {
    const v = JSON.parse(localStorage.getItem(KEY) ?? 'null');
    return Array.isArray(v) ? v.filter((x): x is number => typeof x === 'number') : [];
  } catch { return []; }
}

export function writeConnected(ids: number[]) {
  try { localStorage.setItem(KEY, JSON.stringify(ids)); } catch { /* saqlanmasa ham ishlaydi */ }
  window.dispatchEvent(new Event(CONNECTED_EVENT));
}
