import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { localName } from '../../lib/localName';
import type { Language } from '../../stores/preferences';
import type { Invoice } from './sales';

/** Pharmacy and branch at the top of an invoice or a return receipt, as they were at the moment of the sale. */
export function PaperHeader({ seller, language }: { seller: Invoice['seller']; language: Language }) {
  const t = useTranslation().i18n.getFixedT(language, 'invoice');
  return (
    <header className="space-y-0.5 text-center">
      <p className="text-[1.3em] font-bold">
        <bdi>{localName({ nameEn: seller.nameEn, nameAr: seller.nameAr }, language)}</bdi>
      </p>
      {seller.legalName && (
        <p>
          <bdi>{seller.legalName}</bdi>
        </p>
      )}
      <p>
        <bdi>{localName({ nameEn: seller.branchNameEn, nameAr: seller.branchNameAr }, language)}</bdi>
      </p>
      {(seller.addressLine || seller.city) && (
        <p>
          <bdi>{[seller.addressLine, seller.city].filter(Boolean).join(language === 'ar' ? '، ' : ', ')}</bdi>
        </p>
      )}
      {seller.phone && (
        <p>
          {t('phone')} <bdi dir="ltr">{seller.phone}</bdi>
        </p>
      )}
      {seller.taxRegistrationNumber && (
        <p>
          {t('taxNumber')} <bdi dir="ltr">{seller.taxRegistrationNumber}</bdi>
        </p>
      )}
      {seller.commercialRegistrationNumber && (
        <p>
          {t('commercialNumber')} <bdi dir="ltr">{seller.commercialRegistrationNumber}</bdi>
        </p>
      )}
    </header>
  );
}

export function PaperRow({ label, strong = false, children }: { label: ReactNode; strong?: boolean; children: ReactNode }) {
  return (
    <div className={`flex justify-between gap-2 ${strong ? 'text-[1.25em] font-bold' : ''}`}>
      <dt>{label}</dt>
      <dd className="text-end tabular-nums">{children}</dd>
    </div>
  );
}
