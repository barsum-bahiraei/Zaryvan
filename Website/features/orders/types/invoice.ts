export enum PaymentMethod {
  Cash = 0,
  Online = 1,
  Check = 2,
  TorobPay = 3,
}

export enum DeliveryMethod {
  Pickup = 0,
  Tipax = 2,
  Post = 3,
}

export enum PaymentStatus {
  New = 0,
  ProcessingPayment = 1,
  PaymentCompleted = 2,
  Preparing = 3,
  ReadyForShipment = 4,
  Shipping = 5,
  Delivered = 6,
  Cancelled = 7,
  Failed = 8,
}

export type InvoiceListItem = {
  id: number;
  totalPrice: number;
  discountAmount: number;
  discountCode: string | null;
  totalCount: number;
  createdAt: string;
  expiresAt: string | null;
  address: string;
  paymentMethod: PaymentMethod;
  deliveryMethod: DeliveryMethod;
  paymentStatus: PaymentStatus;
  canRetryPayment: boolean;
};
