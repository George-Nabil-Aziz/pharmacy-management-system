import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { dayIn } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { SelectField, TextAreaField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { cashKey, cashPage, useOwnSession } from '../cash/cash';
import { useUnconfirmed } from '../pos/useUnconfirmed';
import { METHODS, SOURCES, expenseBody, expenseSchema, expensesKey, expensesPage, expensesPath, useExpenseCategories, type Expense, type ExpenseCategory, type ExpenseValues } from './expenses';

/** Records an expense, paid from the own drawer or from elsewhere (US-09-14, US-09-15). */
export function NewExpensePage() {
  const { t } = useTranslation('expenses');
  const { branchId } = useParams() as { branchId: string };
  const categories = useExpenseCategories();
  const [round, setRound] = useState(0);
  return (
    <>
      <PageHeader title={t('new')} />
      <QueryView query={categories}>
        {({ items }) =>
          items.some((c) => c.isActive) ? (
            <NewExpense key={`${branchId}/${round}`} branchId={branchId} categories={items.filter((c) => c.isActive)} onGivenUp={() => setRound(round + 1)} />
          ) : (
            <Alert tone="warning">
              {t('noCategories')}{' '}
              <Link to="/expense-categories" className="underline">
                {t('categories.add')}
              </Link>
            </Alert>
          )
        }
      </QueryView>
    </>
  );
}

function NewExpense({ branchId, categories, onGivenUp }: { branchId: string; categories: ExpenseCategory[]; onGivenUp: () => void }) {
  const { t } = useTranslation('expenses');
  const format = useFormatSettings();
  const navigate = useNavigate();
  const queries = useQueryClient();
  const mayTakeCash = useCan('finance.cash.manage');
  const session = useOwnSession(branchId);
  const unconfirmed = useUnconfirmed('expense', branchId, 'new');
  const { waiting, expired } = unconfirmed;
  const [givingUp, setGivingUp] = useState(false);
  const unsaved = useRef(false);
  const today = dayIn(format.timeZone);
  const { form, field, onSubmit, failure, busy } = useApiForm(
    expenseSchema,
    { expenseCategoryId: '', amount: '', expenseDate: today, paymentSource: 'External', paymentMethod: 'Cash', description: '', referenceNumber: '' },
    async (values: ExpenseValues) => {
      const sent = await unconfirmed.send<Expense>(expensesPath(branchId), expenseBody(values));
      if (!sent) return;
      unsaved.current = false;
      void queries.invalidateQueries({ queryKey: expensesKey(branchId) });
      void queries.invalidateQueries({ queryKey: cashKey(branchId) });
      await navigate(`${expensesPage(branchId)}/${sent.answer.id}`, { replace: true, state: { message: 'recorded' } });
    },
  );
  // Shows what is sent again, also when it is not what was typed here.
  useEffect(() => {
    if (waiting) form.reset({ ...(waiting.body as ExpenseValues), referenceNumber: (waiting.body as ExpenseValues).referenceNumber ?? '' });
  }, [form, waiting]);
  const { isDirty } = form.formState;
  useEffect(() => {
    unsaved.current = isDirty && !waiting;
  }, [isDirty, waiting]);
  const fromDrawer = form.watch('paymentSource') === 'CashDrawer';
  return (
    <form noValidate className="max-w-4xl space-y-6" onSubmit={onSubmit}>
      <UnsavedWarning unsaved={unsaved} />
      <ErrorAlert error={failure} />
      {waiting && (
        <Alert tone="warning">
          <p>{t(expired ? 'unknown.expired' : 'unknown.help')}</p>
          <Button variant="secondary" className="mt-3 text-ink" disabled={busy} onClick={() => setGivingUp(true)}>
            {t('unknown.giveUp')}
          </Button>
        </Alert>
      )}
      <fieldset disabled={waiting !== null} className="grid items-start gap-4 sm:grid-cols-2">
        <SelectField label={t('category')} {...field('expenseCategoryId')}>
          <option value="">{t('choose')}</option>
          {categories.map((c) => (
            <option key={c.id} value={c.id}>
              {localName(c, format.language)}
            </option>
          ))}
        </SelectField>
        <TextField label={t('amountInput', { currency: format.currency })} dir="ltr" inputMode="decimal" autoComplete="off" {...field('amount')} />
        <TextField label={t('date')} type="date" max={today} {...field('expenseDate')} />
        <SelectField label={t('source')} hint={fromDrawer ? t('drawerHint') : undefined} {...field('paymentSource')}>
          {SOURCES.filter((s) => s !== 'CashDrawer' || mayTakeCash).map((s) => (
            <option key={s} value={s}>
              {t(`sources.${s}`)}
            </option>
          ))}
        </SelectField>
        {!fromDrawer && (
          <SelectField label={t('method')} {...field('paymentMethod')}>
            {METHODS.map((m) => (
              <option key={m} value={m}>
                {t(`methods.${m}`)}
              </option>
            ))}
          </SelectField>
        )}
        <TextField label={t('reference')} dir="auto" autoComplete="off" maxLength={50} {...field('referenceNumber')} />
        <div className="sm:col-span-2">
          <TextAreaField label={t('description')} maxLength={500} {...field('description')} />
        </div>
      </fieldset>
      {fromDrawer && session.data === null && (
        <Alert tone="warning">
          {t('noSession')}{' '}
          <Link to={cashPage(branchId)} className="underline">
            {t('openSession')}
          </Link>
        </Alert>
      )}
      <div className="flex flex-wrap gap-3">
        <Button type="submit" busy={busy} disabled={expired}>
          {t(waiting ? 'unknown.repeat' : 'record')}
        </Button>
        <ButtonLink to={expensesPage(branchId)} variant="secondary">
          {t('common:cancel')}
        </ButtonLink>
      </div>
      {givingUp && (
        <ConfirmDialog
          title={t('unknown.giveUp')}
          confirmLabel={t('unknown.giveUp')}
          danger
          onClose={() => setGivingUp(false)}
          onConfirm={async () => {
            unconfirmed.giveUp();
            onGivenUp();
          }}
        >
          <p>{t('unknown.giveUpHelp')}</p>
        </ConfirmDialog>
      )}
    </form>
  );
}
