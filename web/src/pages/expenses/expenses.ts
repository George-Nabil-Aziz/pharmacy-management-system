import { useQuery } from '@tanstack/react-query';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { decimalText } from '../../lib/fields';

/** As the server has them (ExpenseInput). */
export const METHODS = ['Cash', 'Card', 'BankTransfer', 'MobileWallet', 'Other'] as const;
export const SOURCES = ['CashDrawer', 'External'] as const;
export const STATUSES = ['PendingApproval', 'Approved', 'Rejected', 'Reversed'] as const;
/** One that waits or was rejected is in no report. */
export const REPORTED = ['Approved', 'Reversed'] as const;
export const MAX_ATTACHMENTS = 5;
export const MAX_SIZE_MB = 10;
export const REASON = { min: 5, max: 500, code: 'FINANCE.EXPENSE_FIELD_INVALID' };

export interface ExpenseCategory {
  id: string;
  nameAr: string;
  nameEn: string;
  isActive: boolean;
  eTag: string;
}

export interface Expense {
  id: string;
  category: { id: string; nameEn: string; nameAr: string };
  amount: number;
  expenseDate: string;
  paymentMethod: (typeof METHODS)[number];
  /** `CashDrawer`: from the cash session of the user who recorded it. */
  paymentSource: (typeof SOURCES)[number];
  cashSessionId: string | null;
  description: string;
  referenceNumber: string | null;
  status: (typeof STATUSES)[number];
  recordedAt: string;
  recordedByUserId: string;
  recordedByName: string;
  /** The approval or the rejection of one that had to wait. */
  decision?: { at: string; byName: string; reason?: string };
  reversal?: { at: string; businessDate: string; byName: string; reason: string; cashSessionId: string | null };
  /** Always empty in the list. */
  attachments: { id: string; contentType: string; sizeBytes: number; createdAt: string }[];
}

export const CATEGORIES = ['org', 'expense-categories'];
export const expensesPath = (branchId: string) => `/branches/${branchId}/expenses`;
/** Money comes from the own open drawer and goes back into it, so the user must be able to have one. */
export function useMayTakeCash(): boolean {
  const [mayMove, mayOpen] = [useCan('finance.cash.manage'), useCan('sales.cash-sessions.open-close')];
  return mayMove && mayOpen;
}

export const expensesPage = (branchId: string) => `/b/${branchId}/expenses`;
export const expensesKey = (branchId: string) => [['branch', branchId], 'expenses'];

export function useExpenseCategories(enabled = true) {
  return useQuery({ queryKey: CATEGORIES, queryFn: () => apiFetch<{ items: ExpenseCategory[] }>('/expense-categories'), staleTime: 0, enabled });
}

const AMOUNT = 'FINANCE.EXPENSE_AMOUNT_INVALID';
const FIELD = 'FINANCE.EXPENSE_FIELD_INVALID';

export const expenseSchema = z.object({
  expenseCategoryId: z.string().min(1, 'COMMON.REQUIRED'),
  amount: decimalText(2, AMOUNT).refine((v) => v !== '', 'COMMON.REQUIRED').refine((v) => v === '' || (Number(v) > 0 && Number(v) <= 9_999_999.99), AMOUNT),
  expenseDate: z.string().min(1, 'COMMON.REQUIRED'),
  paymentSource: z.enum(SOURCES),
  paymentMethod: z.enum(METHODS),
  description: z.string().trim().min(1, 'COMMON.REQUIRED').max(500, FIELD),
  referenceNumber: z.string().trim().max(50, FIELD),
});

export type ExpenseValues = z.infer<typeof expenseSchema>;

/** The drawer pays in cash only. */
export const expenseBody = (values: ExpenseValues) => ({ ...values, paymentMethod: values.paymentSource === 'CashDrawer' ? 'Cash' : values.paymentMethod, referenceNumber: values.referenceNumber || null });
