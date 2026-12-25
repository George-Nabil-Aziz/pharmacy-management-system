/** One movement of a controlled medicine to a patient, or back. */
export interface RegisterEntry {
  id: string;
  entryNumber: string;
  entryType: 'Dispensing' | 'Reversal';
  occurredAt: string;
  medicineNameEn: string;
  medicineNameAr: string | null;
  strengthText: string | null;
  batchNumber: string;
  quantityBaseUnits: number;
  balanceAfterBaseUnits: number;
  patientName: string;
  prescriberName: string;
  prescriberLicense: string | null;
  prescriptionNumber: string;
  saleNumber: string;
  pharmacistName: string;
}
