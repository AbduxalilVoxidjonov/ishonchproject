import { BookOpen, CalendarCheck, History, LayoutGrid, Package, Receipt, Scale, Sparkles, Wallet, Workflow, type LucideIcon } from 'lucide-react';
import type { SectionId } from './actions';
import { findReportKind, type ReportTabId } from './reportKinds';

/** Yo'nalish ichidagi bitta tab: hisobot turi (Hisobotlar sahifasi shu tur bilan) yoki alohida bo'lim. */
export type DirectionItem = { report: ReportTabId } | { section: SectionId; title: string; icon: LucideIcon; hint?: string };

export type Direction = { id: string; title: string; icon: LucideIcon; items: DirectionItem[] };

/**
 * To'liq (sinov) nusxadagi yo'nalishlar. Chap menyuda har biri bitta band; ichiga kirilganda uning hamma hisobot va vositalari
 * sahifa tepasida tab bo'lib turadi. Reliz ko'rinishida bular yo'q.
 */
export const directions: Direction[] = [
  { id: 'ledger', title: 'Buxgalteriya hisobi', icon: BookOpen, items: [{ report: 'trialBalance' }, { report: 'accountAnalysis' }] },
  { id: 'money', title: "Pul mablag'lari", icon: Wallet, items: [{ report: 'cash' }, { report: 'bank' }, { report: 'bankImport' }] },
  { id: 'debts', title: 'Hisob-kitoblar', icon: Scale, items: [{ report: 'debts' }, { report: 'aging' }, { report: 'act' }, { report: 'letters' }] },
  { id: 'trade', title: 'Savdo va ombor', icon: Package, items: [{ report: 'sales' }, { report: 'stock' }, { report: 'fixedAssets' }] },
  {
    id: 'tax', title: 'Soliq va cheklar', icon: Receipt, items: [
      { report: 'compare' },
    ],
  },
  // BuxgalteriyaOfisi dan olingan vositalar — eski yo'nalishlarga aralashmasin, alohida turadi
  { id: 'auto', title: '1C avtomatlashtirish', icon: Workflow, items: [{ report: 'bankPost' }, { report: 'purchaseFill' }, { report: 'multiOsv' }] },
];

/**
 * «Boshqa» — umumiy sahifalar (bitta bazaga tegishli emas): yo'nalishlardan tashqarida, menyuda alohida turadi va ichida
 * baza tanlash ro'yxati yo'q.
 */
export const general: Direction = {
  id: 'other', title: 'Boshqa', icon: LayoutGrid, items: [
    { section: 'today', title: 'Kundalik nazorat', icon: CalendarCheck },
    { section: 'ai', title: 'AI yordamchi', icon: Sparkles },
    { section: 'journal', title: 'Tarix', icon: History },
  ],
};

/** Tab uchun nom, belgi va izoh. */
export function itemView(item: DirectionItem): { key: string; title: string; icon: LucideIcon; hint: string } {
  if ('report' in item) {
    const k = findReportKind(item.report);
    return { key: `r:${k.id}`, title: k.title, icon: k.icon, hint: k.hint };
  }
  return { key: `s:${item.section}`, title: item.title, icon: item.icon, hint: item.hint ?? item.title };
}

export const isItemOn = (item: DirectionItem, section: SectionId, report: ReportTabId) =>
  'report' in item ? section === 'reports' && report === item.report : section === item.section;

/** Hozir ochiq sahifa qaysi yo'nalishga (yoki «Boshqa» ga) tegishli; Bazalar, Sozlamalar — hech biriga. */
export const directionOf = (section: SectionId, report: ReportTabId) =>
  [...directions, general].find((d) => d.items.some((i) => isItemOn(i, section, report))) ?? null;
