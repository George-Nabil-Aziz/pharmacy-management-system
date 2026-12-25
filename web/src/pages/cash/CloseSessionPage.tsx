import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate, useParams } from 'react-router';
import { z } from 'zod';
import { apiFetch, hasCode } from '../../api/client';
import { useSession } from '../../auth/session';
import { decimalText, orNull, wholeText } from '../../lib/fields';
import { formatMoney, toWesternDigits } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { TextAreaField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { cashKey, cashPage, cashPath, countedPiastres, DENOMINATIONS, poundsText, type CashSession } from './cash';

/** Counts the drawer and closes the session: one's own (US-06-10) or, as a manager, somebody else's (US-06-11). */
export function CloseSessionPage() {
  const { t } = useTranslation('cash');
  const { branchId, sessionId } = useParams() as { branchId: string; sessionId: string };
  const userId = useSession((s) => s.me!.userId);
  const session = useQuery({ queryKey: [...cashKey(branchId), 'detail', sessionId], queryFn: () => apiFetch<CashSession>(`${cashPath(branchId)}/${sessionId}`), staleTime: 0 });
  return (
    <QueryView query={session}>
      {(data) => {
        if (data.status === 'Closed') return <Navigate to={`${cashPage(branchId)}/${sessionId}`} replace />;
        const forced = data.userId !== userId;
        return (
          <>
            <PageHeader title={forced ? t('forceCloseOf', { name: data.userName }) : t('close')} description={t(forced ? 'forceCloseHelp' : 'closeHelp')} />
            <CloseForm branchId={branchId} sessionId={sessionId} forced={forced} />
          </>
        );
      }}
    </QueryView>
  );
}

const NOTE = 'SALES.NOTE_INVALID';
const MAX_CASH = 10_000_000;

const schema = (forced: boolean) =>
  z
    .object({
      counts: z.array(wholeText(0, 99_999)),
      countedCash: decimalText(2, 'SALES.AMOUNT_INVALID'),
      varianceNote: z.string().trim().refine((v) => v === '' || (v.length >= 5 && v.length <= 250), NOTE),
      reason: z.string().trim().refine((v) => !forced || (v.length >= 10 && v.length <= 250), 'SALES.REASON_REQUIRED'),
    })
    .refine((v) => v.countedCash !== '' || countedPiastres(v.counts) !== null, { path: ['countedCash'], message: 'COMMON.REQUIRED' })
    .refine((v) => Number(v.countedCash) <= MAX_CASH, { path: ['countedCash'], message: 'SALES.AMOUNT_INVALID' });

function CloseForm({ branchId, sessionId, forced }: { branchId: string; sessionId: string; forced: boolean }) {
  const { t } = useTranslation('cash');
  const format = useFormatSettings();
  const navigate = useNavigate();
  const queries = useQueryClient();
  const keyFor = useIdempotencyKey();
  /** The server only says that the count differs, not by how much: the count stays blind. */
  const [differs, setDiffers] = useState(false);

  const { field, onSubmit, failure, busy, form } = useApiForm(schema(forced), { counts: DENOMINATIONS.map(() => ''), countedCash: '', varianceNote: '', reason: '' }, async (values) => {
    const total = countedPiastres(values.counts);
    const body = {
      countedCash: total === null ? values.countedCash : poundsText(total),
      denominations: total === null ? null : DENOMINATIONS.map((d, i) => ({ denomination: poundsText(d), count: Number(values.counts[i]) })).filter((d) => d.count > 0),
      varianceNote: orNull(values.varianceNote),
      reason: forced ? values.reason : null,
    };
    try {
      await apiFetch(`${cashPath(branchId)}/${sessionId}/${forced ? 'force-close' : 'close'}`, { method: 'POST', body, idempotencyKey: keyFor(body) });
    } catch (error) {
      if (!hasCode(error, 'SALES.VARIANCE_REASON_REQUIRED')) throw error;
      setDiffers(true);
      return;
    }
    await navigate(`${cashPage(branchId)}/${sessionId}`, { replace: true, state: { message: 'closed' } });
    void queries.invalidateQueries({ queryKey: cashKey(branchId) });
  });

  const typed = useWatch({ control: form.control, name: 'counts' });
  const total = countedPiastres(typed.map((c) => toWesternDigits(c).trim()));
  const counting = total !== null;
  // The total is no longer shown then, so nobody could correct a wrong one.
  useEffect(() => {
    if (counting) form.resetField('countedCash');
  }, [counting, form]);

  return (
    <form onSubmit={onSubmit} noValidate className="max-w-3xl">
      <Section title={t('denominations')}>
        <p className="mb-3 text-muted">{t('denominationsHelp')}</p>
        <div className="grid grid-cols-2 items-start gap-4 sm:grid-cols-3">
          {DENOMINATIONS.map((d, i) => (
            <TextField key={d} label={t('countOf', { value: formatMoney(d / 100, format) })} dir="ltr" inputMode="numeric" autoComplete="off" {...field(`counts.${i}`)} />
          ))}
        </div>
      </Section>
      <div className="space-y-4">
        {counting ? (
          <p role="status" className="text-lg">
            {t('total')} <bdi className="font-semibold">{Number.isNaN(total) ? '…' : formatMoney(total / 100, format)}</bdi>
          </p>
        ) : (
          <div className="max-w-xs">
            <TextField label={t('countedCashInput')} hint={t('countedCashHint')} dir="ltr" inputMode="decimal" autoComplete="off" {...field('countedCash')} />
          </div>
        )}
        {forced && <TextAreaField label={t('forceCloseReason')} maxLength={250} {...field('reason')} />}
        {differs && (
          <>
            <Alert tone="warning">{t('differs')}</Alert>
            <TextAreaField label={t('varianceNote')} maxLength={250} {...field('varianceNote')} />
          </>
        )}
        <ErrorAlert error={failure} />
        <div className="flex flex-wrap gap-3">
          <Button type="submit" busy={busy} variant={forced ? 'danger' : 'primary'}>
            {t(forced ? 'forceClose' : 'closeNow')}
          </Button>
          <ButtonLink to={cashPage(branchId)} variant="secondary">
            {t('common:cancel')}
          </ButtonLink>
        </div>
      </div>
    </form>
  );
}
