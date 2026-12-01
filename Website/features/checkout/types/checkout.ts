import { PaymentStatus, type DeliveryMethod, type PaymentMethod } from "@/features/orders/types/invoice";

export { PaymentStatus };

export type CheckoutInput = {
  paymentMethod: PaymentMethod;
  deliveryMethod: DeliveryMethod;
  discountCode?: string | null;
};

export type CheckoutOutput = {
  invoiceId: number;
  paymentId: number;
  subtotal: number;
  discountAmount: number;
  amount: number;
  paymentStatus: PaymentStatus;
  refId: string;
  gatewayUrl: string;
};

export type TorobPayEligibility = {
  eligible: boolean;
  title: string;
  description: string;
};

export type DiscountValidationInput = {
  discountCode: string;
};

export type DiscountValidationOutput = {
  code: string;
  discountAmount: number;
  discountPercentage: number | null;
  minimumPurchaseAmount: number;
  paymentMethod: PaymentMethod | null;
  expireAt: string | null;
};
