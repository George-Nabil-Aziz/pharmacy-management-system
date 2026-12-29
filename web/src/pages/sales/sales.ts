import type { Language } from '../../stores/preferences';
import type { Unit } from '../../stores/cart';

export const STATUSES = ['Completed', 'PartiallyReturned', 'Returned', 'Voided'] as const;
export const METHODS = ['Cash', 'Card'] as const;
export const FORMATS = ['Thermal80mm', 'A4'] as const;

export interface SaleListItem {
  id: string;
  invoiceNumber: string;
  status: (typeof STATUSES)[number];
  businessDate: string;
  completedAt: string;
  cashierUserId: string;
  cashierName: string;
  totalAmount: number;
  paymentMethods: (typeof METHODS)[number][];
}

export interface SaleBatch {
  id: string;
  batchNumber: string;
  expiryDate: string;
  quantityBaseUnits: number;
  /** The costs are missing for users who may not see them. */
  unitCost?: number;
  costAmount?: number;
}

export interface SaleLine {
  id: string;
  lineNumber: number;
  cartLine: number;
  medicineId: string;
  medicineNameEn: string;
  medicineNameAr: string | null;
  unit: Unit;
  packSize: number;
  baseUnitNameEn: string;
  baseUnitNameAr: string | null;
  quantity: number;
  quantityBaseUnits: number;
  unitPrice: number;
  grossAmount: number;
  lineDiscountAmount: number;
  invoiceDiscountShare: number;
  netAmount: number;
  taxRatePercent: number;
  taxAmount: number;
  totalAmount: number;
  returnedQuantityBaseUnits: number;
  /** The prescription item it was dispensed for, with what remained of it after the sale. */
  prescription: { itemId: string; prescriptionNumber: string; remainingBaseUnits: number } | null;
  /** Why somebody picked the batch; null when the system took the first to expire. */
  batchReason: string | null;
  batches: SaleBatch[];
  cogs?: number;
  grossProfit?: number;
}

export interface SalePayment {
  id: string;
  method: (typeof METHODS)[number];
  /** For cash, what stayed in the drawer. Negative for the reversal of a voided sale. */
  amount: number;
  tenderedAmount: number | null;
  changeAmount: number | null;
  terminalReference: string | null;
  cardLast4: string | null;
}

export interface Sale {
  id: string;
  invoiceNumber: string;
  status: (typeof STATUSES)[number];
  businessDate: string;
  completedAt: string;
  cashierUserId: string;
  cashierName: string;
  cashSessionId: string;
  patient: { id: string; fullName: string } | null;
  pricesIncludeTax: boolean;
  grossAmount: number;
  lineDiscountTotal: number;
  invoiceDiscountAmount: number;
  netAmount: number;
  taxAmount: number;
  totalAmount: number;
  changeAmount: number;
  discountPercent: number;
  discountReason: string | null;
  void: { voidedAt: string; reason: string } | null;
  lines: SaleLine[];
  payments: SalePayment[];
  /** Also the ones that wait for an approval or were rejected. */
  returns: { id: string; returnNumber: string | null; status: 'PendingApproval' | 'Completed' | 'Rejected'; businessDate: string; refundTotal: number }[];
  /** `copyNumber` 0 is the original. */
  prints: { copyNumber: number; format: (typeof FORMATS)[number]; language: Language; printedAt: string }[];
  cogs?: number;
  grossProfit?: number;
}

/** What is printed; the names of pharmacy and branch are those of the moment of the sale. */
export interface Invoice {
  copyNumber: number;
  isCopy: boolean;
  printedAt: string;
  format: (typeof FORMATS)[number];
  language: Language;
  timeZone: string;
  footer: string;
  seller: {
    nameAr: string;
    nameEn: string | null;
    legalName: string | null;
    taxRegistrationNumber: string | null;
    commercialRegistrationNumber: string | null;
    branchNameAr: string;
    branchNameEn: string | null;
    addressLine: string | null;
    city: string | null;
    phone: string | null;
  };
  sale: Sale;
  taxes: { ratePercent: number; netAmount: number; taxAmount: number }[];
}

export const salesPath = (branchId: string) => `/branches/${branchId}/sales`;
export const salesPage = (branchId: string) => `/b/${branchId}/sales`;
export const salesKey = (branchId: string) => [['branch', branchId], 'sales'];
