import { z } from 'zod';
import type { Language } from '../../stores/preferences';
import { asText, decimalText, orNull, requiredText, wholeOrNull, wholeText } from '../../lib/fields';
import { localized, localName } from '../../lib/localName';
import { CLASSES, STORAGE, STRENGTH_UNITS, type Ingredient, type Medicine } from './catalog';

const choice = z.object({ id: z.string(), label: z.string() }).nullable();

/** What is created and edited together, with the rules of MedicineValidation on the server. Its limits on text length are on the inputs. */
export const medicineFields = {
  tradeNameEn: requiredText,
  tradeNameAr: z.string(),
  genericName: z.string(),
  code: z.string(),
  categoryId: requiredText,
  manufacturer: choice,
  dosageFormId: requiredText,
  taxCategoryId: z.string(),
  strengthText: z.string(),
  packSize: wholeText(1, 10_000).refine((v) => v !== '', 'COMMON.REQUIRED'),
  allowSplitPack: z.boolean(),
  baseUnitNameEn: requiredText,
  baseUnitNameAr: z.string(),
  packDescription: z.string(),
  descriptionEn: z.string(),
  descriptionAr: z.string(),
  defaultMinStock: wholeText(0, 1_000_000),
  storageCondition: z.enum(STORAGE),
  protectFromLight: z.boolean(),
  storageInstructionsEn: z.string(),
  storageInstructionsAr: z.string(),
};
export const medicineSchema = z.object(medicineFields);
export type MedicineValues = z.infer<typeof medicineSchema>;

export const priceFields = {
  packPrice: decimalText(4, 'CATALOG.PRICE_INVALID').refine((v) => v !== '', 'COMMON.REQUIRED'),
  baseUnitPrice: decimalText(4, 'CATALOG.PRICE_INVALID'),
};

/** Reason of a price, classification or status change. */
export const REASON = { min: 3, max: 200, code: 'CATALOG.REASON_INVALID' };
export const reason = z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code);

export const ingredientFields = {
  ingredients: z
    .array(z.object({ ingredient: choice.refine((v): boolean => v !== null, 'COMMON.REQUIRED'), strengthValue: decimalText(4, 'COMMON.OUT_OF_RANGE').refine((v) => v !== '', 'COMMON.REQUIRED'), strengthUnit: z.enum(STRENGTH_UNITS) }))
    .max(10, 'CATALOG.INGREDIENT_LIMIT_EXCEEDED'),
};
export type IngredientValues = z.infer<z.ZodObject<typeof ingredientFields>>;

export const newMedicineSchema = z.object({ ...medicineFields, ...priceFields, ...ingredientFields, prescriptionClass: z.enum(CLASSES), barcode: z.string(), barcodeFormat: z.enum(['Gtin', 'Internal']) });

/** Names the server uses for fields of these forms. */
export const SERVER_NAMES = {
  manufacturerId: 'manufacturer',
  activeIngredientId: 'ingredient',
  'price.packPrice': 'packPrice',
  'price.baseUnitPrice': 'baseUnitPrice',
  'barcodes.0.code': 'barcode',
  'barcodes.0.format': 'barcodeFormat',
};

export const emptyMedicine: MedicineValues = {
  tradeNameEn: '', tradeNameAr: '', genericName: '', code: '', categoryId: '', manufacturer: null, dosageFormId: '', taxCategoryId: '', strengthText: '', packSize: '', allowSplitPack: false,
  baseUnitNameEn: '', baseUnitNameAr: '', packDescription: '', descriptionEn: '', descriptionAr: '', defaultMinStock: '', storageCondition: 'RoomTemperature', protectFromLight: false,
  storageInstructionsEn: '', storageInstructionsAr: '',
};

export function medicineValues(m: Medicine, language: Language): MedicineValues {
  return {
    tradeNameEn: m.tradeNameEn,
    tradeNameAr: asText(m.tradeNameAr),
    genericName: asText(m.genericName),
    code: m.code,
    categoryId: m.categoryId,
    manufacturer: m.manufacturerId && m.manufacturer ? { id: m.manufacturerId, label: localized(m.manufacturer, language) } : null,
    dosageFormId: m.dosageFormId,
    taxCategoryId: m.taxCategoryId,
    strengthText: asText(m.strengthText),
    packSize: asText(m.packSize),
    allowSplitPack: m.allowSplitPack,
    baseUnitNameEn: m.baseUnitNameEn,
    baseUnitNameAr: asText(m.baseUnitNameAr),
    packDescription: asText(m.packDescription),
    descriptionEn: asText(m.descriptionEn),
    descriptionAr: asText(m.descriptionAr),
    defaultMinStock: asText(m.defaultMinStock),
    storageCondition: m.storageCondition,
    protectFromLight: m.protectFromLight,
    storageInstructionsEn: asText(m.storageInstructionsEn),
    storageInstructionsAr: asText(m.storageInstructionsAr),
  };
}

/** The part of the request that creating and updating have in common; the server reads empty texts as nothing. */
export function medicineBody({ manufacturer, taxCategoryId, packSize, defaultMinStock, ...rest }: MedicineValues) {
  return { ...rest, manufacturerId: manufacturer?.id ?? null, taxCategoryId: orNull(taxCategoryId), packSize: Number(packSize), defaultMinStock: wholeOrNull(defaultMinStock) };
}

export const ingredientValues = (rows: Ingredient[], language: Language): IngredientValues => ({
  ingredients: rows.map((i) => ({ ingredient: { id: i.activeIngredientId, label: localName(i, language) }, strengthValue: asText(i.strengthValue), strengthUnit: i.strengthUnit })),
});

export const ingredientBody = ({ ingredients }: IngredientValues) =>
  ingredients.map((i, sortOrder) => ({ activeIngredientId: i.ingredient?.id, strengthValue: i.strengthValue, strengthUnit: i.strengthUnit, sortOrder }));
