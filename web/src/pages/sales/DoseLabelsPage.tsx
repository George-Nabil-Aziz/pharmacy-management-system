import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { loadTexts } from '../../i18n';
import { formatDate, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { printLabels } from '../../lib/print';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Language } from '../../stores/preferences';
import { Alert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { SelectField } from '../../ui/Field';
import { LabelSheet, type Label } from '../../ui/LabelSheet';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { continuations, LABEL_LANGUAGES, languagesOf, type DoseLabel, type DoseLabelSheet, type LabelLanguage } from './doseLabels';
import { salesKey, salesPage, salesPath } from './sales';

/** Labels for the medicines of a sale that were dispensed (US-08-18). Every reading with a patient is logged by the server. */
export function DoseLabelsPage() {
  const { t } = useTranslation(['doseLabels', 'prescriptions']);
  const { branchId, saleId } = useParams() as { branchId: string; saleId: string };
  const { language } = useFormatSettings();
  const canReadSale = useCan('sales.sales.read');
  const [chosen, setChosen] = useState<LabelLanguage>(language);
  const sheet = useQuery({
    queryKey: [...salesKey(branchId), 'doseLabels', saleId, chosen],
    queryFn: async () => {
      const found = await apiFetch<DoseLabelSheet>(withQuery(`${salesPath(branchId)}/${saleId}/dispensing-labels`, { lang: chosen }));
      for (const needed of languagesOf(found.language)) await Promise.all([loadTexts(needed, 'doseLabels'), loadTexts(needed, 'prescriptions')]);
      return found;
    },
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
  });
  const texts = useLabelTexts();
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={t('title', { number: sheet.data?.invoiceNumber ?? '' })}>
          {sheet.data && <Button onClick={() => printLabels(sheet.data)}>{t('print')}</Button>}
          {canReadSale && (
            <ButtonLink variant="secondary" to={`${salesPage(branchId)}/${saleId}`}>
              {t('back')}
            </ButtonLink>
          )}
        </PageHeader>
        <div className="mb-6 max-w-sm">
          <SelectField label={t('language')} hint={t('size')} value={chosen} onChange={(e) => setChosen(e.target.value as LabelLanguage)}>
            {LABEL_LANGUAGES.map((l) => (
              <option key={l} value={l}>
                {t(`languages.${l}`)}
              </option>
            ))}
          </SelectField>
        </div>
        {sheet.data?.labels.some((l) => l.insteadOf) && (
          <div className="mb-6">
            <Alert tone="warning">
              <p>{t('check')}</p>
              <ul className="list-disc ps-6">
                {sheet.data.labels.filter((l) => l.insteadOf).map((l) => (
                  <li key={`${l.itemId}${l.medicineId}`}>
                    <bdi>{texts.medicine(l, language)}</bdi>
                  </li>
                ))}
              </ul>
            </Alert>
          </div>
        )}
      </div>
      <QueryView query={sheet}>{(data) => <LabelSheet title={t('open')} size={data} labels={data.labels.flatMap((l) => labelsOf(data, l, texts))} />}</QueryView>
    </>
  );
}

type Texts = ReturnType<typeof useLabelTexts>;

/** The words of a label in the language of the label, which can be another one than that of the interface. */
function useLabelTexts() {
  const { i18n } = useTranslation();
  const format = useFormatSettings();
  const t = (language: Language, key: string, values: Record<string, string> = {}) => String(i18n.getFixedT(language, 'doseLabels')(key, values));
  const named = (m: { nameEn: string; nameAr: string | null; strengthText: string | null }, language: Language) => [localName(m, language), m.strengthText].filter(Boolean).join(' ');
  return {
    t,
    medicine: (l: DoseLabel, language: Language) =>
      named({ nameEn: l.medicineNameEn, nameAr: l.medicineNameAr, strengthText: l.strengthText }, language) + (l.insteadOf ? ` (${t(language, 'insteadOf')} ${named(l.insteadOf, language)})` : ''),
    /** As it was registered; only the route is a choice of a list and has both languages. */
    dose: (l: DoseLabel, language: Language) => [l.dosage, l.frequency, l.route && String(i18n.getFixedT(language, 'prescriptions')(`routes.${l.route}`)), l.instructions].filter(Boolean).join(' · '),
    quantity: (l: DoseLabel, language: Language) => `${formatNumber(l.quantityBaseUnits, { ...format, language })} ${localName({ nameEn: l.baseUnitNameEn, nameAr: l.baseUnitNameAr }, language)}`,
    date: (day: string, language: Language) => formatDate(day, { ...format, language }),
  };
}

/** The label of a medicine, and the ones that continue it when its text is too long. */
function labelsOf(sheet: DoseLabelSheet, label: DoseLabel, texts: Texts): Label[] {
  const id = `${label.itemId}${label.medicineId}`;
  const languages = languagesOf(sheet.language);
  const more = continuations(languages.map((language) => ({ language, medicine: texts.medicine(label, language), dose: texts.dose(label, language) })));
  return [
    { id, copies: 1, content: <MainLabel sheet={sheet} label={label} texts={texts} continued={more.length > 0} /> },
    ...more.map(({ language, text }, i) => ({
      id: `${id}-${i}`,
      copies: 1,
      content: (
        <div dir={language === 'ar' ? 'rtl' : 'ltr'} lang={language} className="text-[6pt] leading-[1.2]">
          <p className="flex justify-between gap-1 font-bold">
            <bdi className="truncate">{label.patientName ?? '—'}</bdi>
            <span className="shrink-0">{texts.t(language, 'part', { part: String(i + 1), parts: String(more.length) })}</span>
          </p>
          <p className="break-words">
            <bdi>{text}</bdi>
          </p>
        </div>
      ),
    })),
  ];
}

function MainLabel({ sheet, label, texts, continued }: { sheet: DoseLabelSheet; label: DoseLabel; texts: Texts; continued: boolean }) {
  const languages = languagesOf(sheet.language);
  const [first] = languages;
  const both = languages.length > 1;
  const each = (text: (language: Language) => string) => [...new Set(languages.map(text))].map((value, i) => (
    <span key={value}>
      {i > 0 && ' / '}
      <bdi>{value}</bdi>
    </span>
  ));
  return (
    <div dir={first === 'ar' ? 'rtl' : 'ltr'} lang={first} className="flex h-full flex-col justify-between text-[6pt] leading-[1.2]">
      <p className="truncate">
        {each((l) => texts.t(l, 'patient'))}: <bdi className="font-bold">{label.patientName ?? '—'}</bdi>
      </p>
      {languages.map((language) => (
        <div key={language} dir={language === 'ar' ? 'rtl' : 'ltr'} lang={language}>
          <p className={`font-bold break-words ${both ? 'line-clamp-1' : 'line-clamp-2'}`}>
            <bdi>{texts.medicine(label, language)}</bdi>
          </p>
          <p className={`break-words ${both ? 'line-clamp-2' : 'line-clamp-4'}`}>
            <bdi>{texts.dose(label, language)}</bdi>
          </p>
        </div>
      ))}
      <div>
        {continued && <p className="truncate font-bold">{each((l) => texts.t(l, 'continued'))}</p>}
        <p className="flex justify-between gap-1">
          <span className="truncate">
            {!both && <>{texts.t(first, 'quantity')}: </>}
            {each((l) => texts.quantity(label, l))}
          </span>
          <bdi className="shrink-0">{texts.date(sheet.dispensedOn, first)}</bdi>
        </p>
        <p className="truncate">
          {!both && <>{texts.t(first, 'prescription')} </>}
          <bdi dir="ltr">{label.prescriptionNumber}</bdi>
          {both && sheet.branchPhone && (
            <>
              {' '}
              · <bdi dir="ltr">{sheet.branchPhone}</bdi>
            </>
          )}
        </p>
        <p className="truncate">
          {each((l) => localName({ nameEn: sheet.branchNameEn, nameAr: sheet.branchNameAr }, l))}
          {!both && sheet.branchPhone && (
            <>
              {' '}
              · <bdi dir="ltr">{sheet.branchPhone}</bdi>
            </>
          )}
        </p>
      </div>
    </div>
  );
}
