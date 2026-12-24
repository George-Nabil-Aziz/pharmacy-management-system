import { useQuery } from '@tanstack/react-query';
import { apiFetch, withQuery } from '../../api/client';
import { localName } from '../../lib/localName';
import type { Language } from '../../stores/preferences';
import type { Choice } from '../../ui/Combobox';
import type { Page } from '../../ui/DataTable';

export const CATALOG = ['org', 'catalog'];
export const MEDICINES = [...CATALOG, 'medicines'];

export const CLASSES = ['OTC', 'PrescriptionOnly', 'Controlled'] as const;
export const STORAGE = ['RoomTemperature', 'Refrigerated2To8C', 'Frozen'] as const;
export const STRENGTH_UNITS = ['mg', 'g', 'mcg', 'IU', 'mL', '%', 'mg/mL', 'mg/5mL', 'mcg/mL', 'IU/mL', 'mg/g', 'mcg/dose', 'mg/dose'] as const;

export interface LocalizedName {
  en: string;
  ar: string | null;
}

export interface Price {
  packPrice: number;
  /** Set by a user; null when the unit price follows from the pack price. */
  baseUnitPrice: number | null;
  /** What one unit is sold for; null when the pack is not split. */
  effectiveBaseUnitPrice: number | null;
}

export interface MedicineListItem {
  id: string;
  code: string;
  tradeNameEn: string;
  tradeNameAr: string | null;
  strengthText: string | null;
  dosageForm: LocalizedName;
  manufacturer: LocalizedName | null;
  prescriptionClass: (typeof CLASSES)[number];
  primaryBarcode: string | null;
  status: 'Active' | 'Inactive';
  price: Price;
}

export interface Barcode {
  id: string;
  code: string;
  format: 'Gtin' | 'Internal';
  isPrimary: boolean;
}

export interface Ingredient {
  activeIngredientId: string;
  nameEn: string;
  nameAr: string | null;
  strengthValue: number;
  strengthUnit: (typeof STRENGTH_UNITS)[number];
}

export interface Medicine extends Omit<MedicineListItem, 'primaryBarcode'> {
  genericName: string | null;
  categoryId: string;
  category: LocalizedName;
  manufacturerId: string | null;
  dosageFormId: string;
  taxCategoryId: string;
  taxCategory: LocalizedName;
  taxRatePercent: number;
  ingredients: Ingredient[];
  barcodes: Barcode[];
  packSize: number;
  baseUnitNameEn: string;
  baseUnitNameAr: string | null;
  allowSplitPack: boolean;
  packDescription: string | null;
  descriptionEn: string | null;
  descriptionAr: string | null;
  defaultMinStock: number | null;
  storageCondition: (typeof STORAGE)[number];
  protectFromLight: boolean;
  storageInstructionsEn: string | null;
  storageInstructionsAr: string | null;
  branchPrices: (Price & { branchId: string })[];
  /** Only for those who may see costs. */
  lastPurchaseCost?: number;
  deactivatedAt: string | null;
  deactivationReason: string | null;
}

/** Filters that stay folded until one of them is used. */
export const MORE_FILTERS = ['manufacturerId', 'activeIngredientId', 'storageCondition', 'taxCategoryId', 'hasBarcode'];
/** The query parameters of GET /catalog/medicines that the list uses. */
export const FILTERS = ['status', 'categoryId', 'dosageFormId', 'prescriptionClass', 'sort', ...MORE_FILTERS];

/** An entry of a reference list. */
export interface ReferenceItem {
  id: string;
  nameEn: string;
  nameAr: string | null;
  isActive: boolean;
  countryCode?: string;
  code?: string;
  etag: string;
}

export interface Category extends Omit<ReferenceItem, 'countryCode' | 'code'> {
  level: number;
  sortOrder: number;
  children: Category[];
}

export interface TaxCategory extends ReferenceItem {
  code: string;
  ratePercent: number;
  requiresReview: boolean;
  isDefault: boolean;
}

export type ReferenceKind = 'manufacturers' | 'active-ingredients' | 'dosage-forms';

export const referencePath = (kind: ReferenceKind | 'categories' | 'tax-categories') => `/catalog/${kind}`;

/** Search of a reference list for a Combobox: `<Combobox {...referenceChoices('manufacturers', language)} … />`. */
export const referenceChoices = (kind: ReferenceKind, language: Language) => ({
  queryKey: [...CATALOG, kind, 'choices', language],
  load: async (id: string) => localName(await apiFetch<ReferenceItem>(`${referencePath(kind)}/${id}`), language),
  search: async (q: string): Promise<Choice[]> =>
    (await apiFetch<Page<ReferenceItem>>(withQuery(referencePath(kind), { q, isActive: 'true', pageSize: 20 }))).items.map((i) => ({ id: i.id, label: localName(i, language) })),
});

/** The dosage forms that can be chosen: a few dozen at most. */
export function useDosageForms() {
  return useQuery({ queryKey: [...CATALOG, 'dosage-forms', 'all'], queryFn: async () => (await apiFetch<Page<ReferenceItem>>('/catalog/dosage-forms?pageSize=100')).items });
}

export function useTaxCategories() {
  return useQuery({ queryKey: [...CATALOG, 'tax-categories'], queryFn: async () => (await apiFetch<{ items: TaxCategory[] }>('/catalog/tax-categories')).items });
}

export function useCategories() {
  return useQuery({ queryKey: [...CATALOG, 'categories'], queryFn: () => apiFetch<Category[]>('/catalog/categories/tree') });
}

/** Every category of the tree, each one directly before its children. */
export const flatten = (tree: Category[]): Category[] => tree.flatMap((c) => [c, ...flatten(c.children)]);

/** The full place of a category, such as `Medicines › Painkillers`, by its id. */
export function categoryPaths(tree: Category[], language: Language, above = ''): Map<string, string> {
  return new Map(
    tree.flatMap((c) => {
      const path = above + localName(c, language);
      return [[c.id, path] as const, ...categoryPaths(c.children, language, `${path} › `)];
    }),
  );
}
