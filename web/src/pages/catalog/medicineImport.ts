import { CATALOG } from './catalog';

export const IMPORTS = '/catalog/imports';
export const MAX_FILE_BYTES = 10 * 1024 * 1024;

/** The columns that the server knows, and whether a file must have them; it refuses any other. */
export const MEDICINE_COLUMNS = {
  code: false, tradeNameEn: true, tradeNameAr: false, genericName: false, category: true, manufacturer: false, dosageForm: true, strengthText: false, ingredients: false, packSize: true, baseUnitNameEn: true, baseUnitNameAr: false,
  allowSplitPack: false, prescriptionClass: false, taxCategory: false, storageCondition: false, protectFromLight: false, storageInstructionsEn: false, storageInstructionsAr: false, defaultMinStock: false, barcodes: false,
  sellingPrice: true, baseUnitPrice: false, lastPurchaseCost: false, descriptionEn: false, descriptionAr: false, status: false,
} as const;

/** Why the server could not read a file as a table of these columns. */
export const FILE_REASONS = ['incompleteUpload', 'empty', 'notCsv', 'unknownColumn', 'repeatedColumn', 'missingColumn', 'noRows'] as const;

export const OUTCOMES = ['Create', 'Update', 'Unchanged', 'Error'] as const;
export type Outcome = (typeof OUTCOMES)[number];

export interface ImportOptions {
  matchBy: 'Barcode' | 'Code';
  createMissingReferenceData: boolean;
  confirmLargePriceChanges: boolean;
  confirmDuplicates: boolean;
}

export interface ImportJob {
  id: string;
  dryRun: boolean;
  status: 'Completed' | 'CompletedWithErrors' | 'Failed';
  totalRows: number;
  counts: Record<'create' | 'update' | 'unchanged' | 'error', number>;
  /** Rows with a new pack price whose price for one unit stays. */
  unitPriceStays: number;
  newReferenceData: { kind: 'category' | 'manufacturer' | 'ingredient' | 'dosageForm'; name: string }[];
}

export interface RowProblem {
  /** Empty when the whole row is wrong. */
  column: string;
  code: string;
  value: string | null;
  otherRow: number | null;
  medicine: string | null;
}

export interface ImportRow {
  row: number;
  outcome: Outcome;
  medicineId: string | null;
  code: string | null;
  name: string | null;
  errors: RowProblem[];
  changes: { column: string; from: string | null; to: string | null; unitPriceStays: string | null }[];
}

export const rowsKey = (jobId: string) => [...CATALOG, 'imports', jobId, 'rows'];

/** Reasons that mean something else in a file than on a form: a key below `problems`, by the code and sometimes the column. */
export function ownProblem({ code, column }: RowProblem): string | undefined {
  if (code === 'COMMON.INVALID_ENUM') return column === 'prescriptionClass' || column === 'storageCondition' || column === 'status' ? column : 'yesNo';
  if (code === 'CATALOG.REFERENCE_DATA_NOT_FOUND') return column === 'taxCategory' ? 'taxCategory' : 'missingName';
  if (code === 'COMMON.OUT_OF_RANGE') return column === 'packSize' || column === 'defaultMinStock' ? column : undefined;
  return { 'COMMON.REQUIRED': 'required', 'CATALOG.POSSIBLE_DUPLICATE': 'possibleDuplicate', 'CATALOG.PRICE_CHANGE_CONFIRMATION_REQUIRED': 'largePrice', 'CATALOG.MEDICINE_HAS_STOCK': 'hasStock', 'CATALOG.CODE_DUPLICATE': 'codeDuplicate' }[code];
}
