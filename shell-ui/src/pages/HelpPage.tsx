import { Bug, Copy, Download, FolderOpen, Info, Phone, RefreshCw, Send, Settings2 } from 'lucide-react';
import type { AppInfo, HelpAction, UpdateStatus } from '../lib/types';
import { Button, Card, PageHeader } from '../components/ui';
import { IntegrationsCards } from '../components/IntegrationsCards';

export function HelpPage({ app, update, onHelp, onCheckUpdate, onInstallUpdate }: {
  app: AppInfo;
  update: UpdateStatus;
  onHelp: (a: HelpAction) => void;
  onCheckUpdate: () => void;
  onInstallUpdate: () => void;
}) {
  return (
    <div className="mx-auto max-w-4xl">
      <PageHeader title="Yordam va sozlamalar" subtitle={`${app.name} · versiya ${app.version}`} />
      <div className="grid grid-cols-1 gap-4 md:grid-cols-2">
        <Card className="p-5">
          <h2 className="font-semibold text-slate-900 dark:text-white">Bog'lanish</h2>
          <p className="mt-1 text-sm text-slate-500">Savol yoki muammo bo'lsa yozing yoki qo'ng'iroq qiling.</p>
          <div className="mt-4 flex flex-col gap-2">
            <Button icon={Phone} onClick={() => onHelp('copyPhone')} className="!justify-start">
              {app.supportPhone} <Copy className="ml-auto h-3.5 w-3.5 text-slate-400" />
            </Button>
            <Button icon={Send} onClick={() => onHelp('telegram')} className="!justify-start">Telegram: @{app.supportTelegram}</Button>
          </div>
        </Card>

        <Card className="p-5">
          <h2 className="font-semibold text-slate-900 dark:text-white">Yangilanish</h2>
          <p className="mt-1 text-sm text-slate-500">
            {update.banner ?? (update.checking ? 'Tekshirilmoqda…' : 'Yangi versiyalar GitHub Release\'dan olinadi.')}
          </p>
          <div className="mt-4 flex flex-wrap gap-2">
            {update.banner
              ? <Button variant="primary" icon={Download} onClick={onInstallUpdate}>Yangilash</Button>
              : <Button variant="primary" icon={RefreshCw} onClick={onCheckUpdate} disabled={update.checking}>
                  {update.checking ? 'Tekshirilmoqda…' : 'Yangilanishni tekshirish'}
                </Button>}
            <Button icon={Settings2} onClick={() => onHelp('updateSettings')}>Sozlamalar</Button>
          </div>
        </Card>

        <IntegrationsCards />

        <Card className="p-5">
          <h2 className="font-semibold text-slate-900 dark:text-white">Xatolar jurnali</h2>
          <p className="mt-1 text-sm text-slate-500">Xato va ogohlantirishlar IshonchLogs yig'uvchisiga yuboriladi (manzil berilgan bo'lsa).</p>
          <div className="mt-4"><Button icon={Bug} onClick={() => onHelp('problemLog')}>Yig'uvchi sozlamalari</Button></div>
        </Card>

        <Card className="p-5">
          <h2 className="font-semibold text-slate-900 dark:text-white">Ma'lumotlar</h2>
          <p className="mt-1 break-all text-sm text-slate-500">{app.dataFolder}</p>
          <div className="mt-4 flex flex-wrap gap-2">
            <Button icon={FolderOpen} onClick={() => onHelp('dataFolder')}>Papkani ochish</Button>
            <Button icon={Info} onClick={() => onHelp('about')}>Dastur haqida</Button>
          </div>
        </Card>
      </div>

      <Card className="mt-4 p-5">
        <h2 className="font-semibold text-slate-900 dark:text-white">Tezkor tugmalar</h2>
        <div className="mt-3 grid grid-cols-1 gap-x-8 gap-y-1.5 text-sm text-slate-600 dark:text-slate-300 md:grid-cols-2">
          {[
            ['Ctrl+K', 'Baza yoki amal qidirish'],
            ['Enter / ikki marta bosish', 'Tanlangan bazani 1C da ochish'],
            ['Ctrl+P', 'Bazani tepaga qadash'],
            ['Ctrl+bosish', 'Shu qiymat bo\'yicha filtr'],
            ['Ctrl+Tab, Ctrl+W', 'Tablar: keyingisi, yopish'],
            ['Ctrl+T', 'Bosh sahifa'],
            ['Ctrl + g\'ildirak', 'Masshtab'],
            ['Esc', 'Qidiruvni tozalash'],
          ].map(([k, v]) => (
            <div key={k} className="flex justify-between gap-4 border-b border-slate-100 py-1 dark:border-slate-800">
              <span className="font-medium">{k}</span><span className="text-slate-500">{v}</span>
            </div>
          ))}
        </div>
      </Card>
    </div>
  );
}
