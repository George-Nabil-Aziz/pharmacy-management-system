import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Language } from '../../stores/preferences';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { showExpiry } from '../receipts/receipts';
import { returnsPage } from '../returns/returns';
import { ReturnStatus } from '../returns/ReturnStatus';
import { FORMATS, salesKey, salesPage, salesPath, type Sale, type SaleLine } from './sales';
import { doseLabelsPage } from './doseLabels';
import { SaleStatus } from './SaleStatus';
import { useInvoicePrinting, type PrintChoice } from './useInvoicePrinting';
import { VoidDialog } from './VoidDialog';

/** One sale as it was completed, with its batches, payments and prints (US-06-17, US-06-18). */
export function SalePage() {
  const { branchId, saleId } = useParams() as { branchId: string; saleId: string };
  const sale = useQuery({ queryKey: [...salesKey(branchId), 'detail', saleId], queryFn: () => apiFetch<Sale>(`${salesPath(branchId)}/${saleId}`), staleTime: 0 });
  return <QueryView query={sale}>{(data) => <SaleView key={saleId} branchId={branchId} sale={data} />}</QueryView>;
}

function SaleView({ branchId, sale }: { branchId: string; sale: Sale }) {
  const { t } = useTranslation(['sales', 'returns', 'doseLabels']);
  const format = useFormatSettings();
  const queries = useQueryClient();
  const entityPath = useEntityPath();
  const userId = useSession((s) => s.me!.userId);
  const printing = useInvoicePrinting(branchId);
  const [choosing, setChoosing] = useState(false);
  const [voiding, setVoiding] = useState(false);
  const [voided, setVoided] = useState(false);
  const [canSell, canReturn, canReadPrescriptions] = [useCan('sales.pos.sell'), useCan('sales.returns.create'), useCan('prescriptions.prescriptions.read')];
  const patientPath = sale.patient && entityPath({ type: 'Patient', id: sale.patient.id }, branchId);
  const money = (value: number) => <bdi>{formatMoney(value, format)}</bdi>;
  const time = (value: string) => <bdi>{formatDateTime(value, format)}</bdi>;
  // The session of a colleague is only for managers.
  const mayOpenSession = useCan('sales.cash-sessions.manage') || sale.cashierUserId === userId;
  const session = mayOpenSession ? entityPath({ type: 'CashSession', id: sale.cashSessionId }, branchId) : null;
  const withCosts = sale.cogs !== undefined;

  const print = async (choice?: PrintChoice) => {
    const printed = await printing.print(sale.id, choice);
    if (printed) await queries.invalidateQueries({ queryKey: [...salesKey(branchId), 'detail', sale.id] });
    return printed;
  };
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={sale.invoiceNumber} description={<SaleStatus status={sale.status} />}>
          <Button busy={printing.busy} onClick={() => void print()}>
            {t(sale.prints.length > 0 ? 'reprint' : 'print')}
          </Button>
          <Button variant="secondary" onClick={() => setChoosing(true)}>
            {t('printAs')}
          </Button>
          {canReadPrescriptions && !sale.void && sale.lines.some((l) => l.prescription) && (
            <ButtonLink variant="secondary" to={doseLabelsPage(branchId, sale.id)}>
              {t('doseLabels:open')}
            </ButtonLink>
          )}
          {canReturn && (sale.status === 'Completed' || sale.status === 'PartiallyReturned') && (
            <ButtonLink variant="secondary" to={`${salesPage(branchId)}/${sale.id}/return`}>
              {t('return')}
            </ButtonLink>
          )}
          {canSell && sale.status === 'Completed' && (
            <Button variant="danger" onClick={() => setVoiding(true)}>
              {t('void.title')}
            </Button>
          )}
        </PageHeader>
        {voided && (
          <div className="mb-4">
            <Alert>{t('void.done')}</Alert>
          </div>
        )}
        {!choosing && (
          <div className="mb-4 empty:hidden">
            <ErrorAlert error={printing.failure} />
          </div>
        )}
        <div className="mb-8">
          <Facts
            items={[
              { label: t('completedAt'), value: time(sale.completedAt) },
              { label: t('cashier'), value: <bdi>{sale.cashierName}</bdi> },
              ...(sale.patient
                ? [
                    {
                      label: t('patient'),
                      value: patientPath ? (
                        <Link to={patientPath} className="text-accent underline">
                          <bdi>{sale.patient.fullName}</bdi>
                        </Link>
                      ) : (
                        <bdi>{sale.patient.fullName}</bdi>
                      ),
                    },
                  ]
                : []),
              ...(session ? [{ label: t('session'), value: <Link to={session} className="text-accent underline">{t('openSession')}</Link> }] : []),
              { label: t('gross'), value: money(sale.grossAmount) },
              { label: t('discounts'), value: money(sale.lineDiscountTotal + sale.invoiceDiscountAmount) },
              { label: t('net'), value: money(sale.netAmount) },
              { label: t('tax'), value: money(sale.taxAmount) },
              { label: t('total'), value: <strong>{money(sale.totalAmount)}</strong> },
              { label: t('change'), value: money(sale.changeAmount) },
              ...(sale.discountReason ? [{ label: t('discountReason'), value: <bdi>{sale.discountReason}</bdi> }] : []),
              ...(withCosts
                ? [
                    { label: t('cogs'), value: money(sale.cogs!) },
                    { label: t('grossProfit'), value: money(sale.grossProfit!) },
                  ]
                : []),
              ...(sale.void
                ? [
                    { label: t('voidedAt'), value: time(sale.void.voidedAt) },
                    { label: t('voidReason'), value: <bdi>{sale.void.reason}</bdi> },
                  ]
                : []),
            ]}
          />
          <p className="mt-2 text-sm text-muted">{t(sale.pricesIncludeTax ? 'pricesWithTax' : 'pricesWithoutTax')}</p>
        </div>
        <Section title={t('lines')}>
          <Lines lines={sale.lines} withCosts={withCosts} />
        </Section>
        <Section title={t('payments')}>
          <DataTable
            caption={t('payments')}
            rows={sale.payments}
            empty={t('noPayments')}
            columns={[
              { header: t('paidWith'), cell: (p) => t(`methods.${p.method}`) },
              { header: t('amount'), numeric: true, cell: (p) => money(p.amount) },
              { header: t('tendered'), numeric: true, cell: (p) => p.tenderedAmount !== null && money(p.tenderedAmount) },
              { header: t('change'), numeric: true, cell: (p) => p.changeAmount !== null && money(p.changeAmount) },
              { header: t('reference'), cell: (p) => <bdi dir="ltr">{p.terminalReference}</bdi> },
              { header: t('last4'), cell: (p) => <bdi dir="ltr">{p.cardLast4}</bdi> },
            ]}
          />
        </Section>
        {sale.returns.length > 0 && (
          <Section title={t('returns')}>
            <DataTable
              caption={t('returns')}
              rows={sale.returns}
              empty=""
              columns={[
                {
                  header: t('returns:number'),
                  cell: (r) => (
                    <Link to={`${returnsPage(branchId)}/${r.id}`} className="text-accent underline">
                      {r.returnNumber ? <bdi dir="ltr">{r.returnNumber}</bdi> : t('returns:noNumber')}
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (r) => <ReturnStatus status={r.status} /> },
                { header: t('returns:refundTotal'), numeric: true, cell: (r) => money(r.refundTotal) },
              ]}
            />
          </Section>
        )}
        <Section title={t('prints')}>
          <DataTable
            caption={t('prints')}
            rows={sale.prints.map((p) => ({ ...p, id: String(p.copyNumber) }))}
            empty={t('noPrints')}
            columns={[
              { header: t('copy'), cell: (p) => (p.copyNumber === 0 ? t('original') : t('copyNumber', { number: formatNumber(p.copyNumber, format) })) },
              { header: t('printedAt'), cell: (p) => time(p.printedAt) },
              { header: t('paper'), cell: (p) => t(`papers.${p.format}`) },
              { header: t('language'), cell: (p) => t(`languages.${p.language}`) },
            ]}
          />
        </Section>
      </div>
      {voiding && (
        <VoidDialog
          branchId={branchId}
          sale={sale}
          onClose={() => setVoiding(false)}
          onVoided={() => {
            setVoiding(false);
            setVoided(true);
          }}
        />
      )}
      {choosing && <PrintDialog busy={printing.busy} failure={printing.failure} onClose={() => setChoosing(false)} onPrint={async (choice) => (await print(choice)) && setChoosing(false)} />}
      {printing.paper}
    </>
  );
}

function Lines({ lines, withCosts }: { lines: SaleLine[]; withCosts: boolean }) {
  const { t } = useTranslation(['sales', 'returns']);
  const format = useFormatSettings();
  const number = (value: number) => formatNumber(value, format);
  const money = (value: number, decimals: 2 | 4 = 2) => <bdi>{formatMoney(value, format, decimals)}</bdi>;
  const unitName = (l: SaleLine) => localName({ nameEn: l.baseUnitNameEn, nameAr: l.baseUnitNameAr }, format.language);
  return (
    <DataTable
      caption={t('lines')}
      rows={lines}
      empty=""
      columns={[
        { header: t('medicine'), cell: (l) => (
            <>
              <MedicineName medicine={{ tradeNameEn: l.medicineNameEn, tradeNameAr: l.medicineNameAr }} />
              {l.prescription && (
                <p className="text-sm text-muted">
                  {t('prescription')} <bdi dir="ltr">{l.prescription.prescriptionNumber}</bdi>
                </p>
              )}
            </>
          ),
        },
        {
          header: t('quantity'),
          cell: (l) => (
            <span className="whitespace-nowrap">
              <bdi>{number(l.quantity)}</bdi> <bdi>{l.unit === 'Pack' ? t('pack') : unitName(l)}</bdi>
            </span>
          ),
        },
        {
          header: t('batches'),
          cell: (l) => (
            <ul className="text-sm">
              {l.batches.map((b) => (
                <li key={b.id} className="whitespace-nowrap">
                  <bdi dir="ltr">{b.batchNumber}</bdi> · <bdi dir="ltr">{showExpiry(b.expiryDate)}</bdi> · <bdi>{number(b.quantityBaseUnits)}</bdi> <bdi>{unitName(l)}</bdi>
                  {b.unitCost !== undefined && <> · {money(b.unitCost, 4)}</>}
                </li>
              ))}
              {l.batchReason && (
                <li>
                  {t('chosenBatch')} <bdi>{l.batchReason}</bdi>
                </li>
              )}
            </ul>
          ),
        },
        { header: t('unitPrice'), numeric: true, cell: (l) => money(l.unitPrice, 4) },
        { header: t('discount'), numeric: true, cell: (l) => money(l.lineDiscountAmount + l.invoiceDiscountShare) },
        { header: t('taxOf'), numeric: true, cell: (l) => money(l.taxAmount) },
        { header: t('lineTotal'), numeric: true, cell: (l) => money(l.totalAmount) },
        ...(withCosts
          ? [
              { header: t('cogs'), numeric: true, cell: (l: SaleLine) => money(l.cogs!) },
              { header: t('grossProfit'), numeric: true, cell: (l: SaleLine) => money(l.grossProfit!) },
            ]
          : []),
      ]}
    />
  );
}

function PrintDialog({ busy, failure, onPrint, onClose }: { busy: boolean; failure: unknown; onPrint: (choice: PrintChoice) => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation(['sales', 'returns']);
  const [choice, setChoice] = useState<Required<PrintChoice>>({ format: 'A4', language: useFormatSettings().language });
  return (
    <FormDialog
      title={t('printAs')}
      submitLabel={t('printNow')}
      busy={busy}
      failure={failure}
      onClose={onClose}
      onSubmit={(e) => {
        e.preventDefault();
        void onPrint(choice);
      }}
    >
      <SelectField label={t('paper')} value={choice.format} onChange={(e) => setChoice({ ...choice, format: e.target.value as (typeof FORMATS)[number] })}>
        {FORMATS.map((f) => (
          <option key={f} value={f}>
            {t(`papers.${f}`)}
          </option>
        ))}
      </SelectField>
      <SelectField label={t('language')} value={choice.language} onChange={(e) => setChoice({ ...choice, language: e.target.value as Language })}>
        <option value="ar">{t('languages.ar')}</option>
        <option value="en">{t('languages.en')}</option>
      </SelectField>
      <p className="text-sm text-muted">{t('pdfHint')}</p>
    </FormDialog>
  );
}
