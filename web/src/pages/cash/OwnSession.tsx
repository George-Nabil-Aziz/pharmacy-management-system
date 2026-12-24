import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch, hasCode } from '../../api/client';
import { decimalText } from '../../lib/fields';
import { formatDateTime, formatMoney } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { TextField } from '../../ui/Field';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { cashKey, cashPage, cashPath, useOwnSession } from './cash';

export function OwnSession({ branchId }: { branchId: string }) {
  const { t } = useTranslation('cash');
  const format = useFormatSettings();
  const own = useOwnSession(branchId);
  return (
    <Section title={t('own')}>
      <QueryView query={own}>
        {(session) =>
          session ? (
            <div className="space-y-4">
              <Facts
                items={[
                  { label: t('openedAt'), value: <bdi>{formatDateTime(session.openedAt, format)}</bdi> },
                  { label: t('openingFloat'), value: <bdi>{formatMoney(session.openingFloat, format)}</bdi> },
                ]}
              />
              <div className="flex flex-wrap gap-3">
                <ButtonLink to={`${cashPage(branchId)}/${session.id}/close`}>{t('close')}</ButtonLink>
                <ButtonLink to={`${cashPage(branchId)}/${session.id}`} variant="secondary">
                  {t('details')}
                </ButtonLink>
              </div>
            </div>
          ) : (
            <OpenForm branchId={branchId} />
          )
        }
      </QueryView>
    </Section>
  );
}

const schema = z.object({ openingFloat: decimalText(2, 'SALES.AMOUNT_INVALID').refine((v) => v !== '', 'COMMON.REQUIRED').refine((v) => Number(v) <= 100_000, 'SALES.AMOUNT_INVALID') });

/** Opens a cash session; also shown at the POS, where nothing can be sold without one. */
export function OpenForm({ branchId }: { branchId: string }) {
  const { t } = useTranslation('cash');
  const queries = useQueryClient();
  const keyFor = useIdempotencyKey();
  const refresh = () => queries.invalidateQueries({ queryKey: cashKey(branchId) });
  const { field, onSubmit, failure, busy } = useApiForm(schema, { openingFloat: '' }, async (body) => {
    try {
      await apiFetch(cashPath(branchId), { method: 'POST', body, idempotencyKey: keyFor(body) });
      await refresh();
    } catch (error) {
      if (!hasCode(error, 'SALES.CASH_SESSION_ALREADY_OPEN')) throw error;
      await refresh(); // opened in another window: show it
    }
  });
  return (
    <form onSubmit={onSubmit} noValidate className="max-w-md space-y-4">
      <p className="text-muted">{t('openHelp')}</p>
      <ErrorAlert error={failure} />
      <TextField label={t('openingFloatInput')} hint={t('openingFloatHint')} dir="ltr" inputMode="decimal" {...field('openingFloat')} />
      <Button type="submit" busy={busy}>
        {t('open')}
      </Button>
    </form>
  );
}
