/** The columns of an import file that the server knows; it refuses any other. */
export const COLUMNS = ['medicineCode', 'batchNumber', 'expiry', 'unitCost', 'quantity', 'unit', 'sellingPriceOverride'] as const;
