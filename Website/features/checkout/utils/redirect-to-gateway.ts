import type { CheckoutOutput } from "../types/checkout";

export function redirectToGateway(payment: CheckoutOutput): HTMLFormElement | null {
  if (!payment.gatewayUrl) return null;

  if (!payment.refId) {
    window.location.assign(payment.gatewayUrl);
    return null;
  }

  const form = document.createElement("form");
  form.method = "POST";
  form.action = payment.gatewayUrl;
  const refId = document.createElement("input");
  refId.type = "hidden";
  refId.name = "RefId";
  refId.value = payment.refId;
  form.appendChild(refId);
  document.body.appendChild(form);
  form.submit();
  return form;
}
