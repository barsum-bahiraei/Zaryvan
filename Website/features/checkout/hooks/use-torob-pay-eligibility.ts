"use client";

import { useQuery } from "@tanstack/react-query";
import { useAuthToken } from "@/features/auth/hooks/use-account";
import { getTorobPayEligibility } from "../services/checkout-service";

export function useTorobPayEligibility(discountCode: string | undefined, cartKey: string) {
  const token = useAuthToken();

  return useQuery({
    queryKey: ["torob-pay-eligibility", token, discountCode, cartKey],
    queryFn: () => getTorobPayEligibility(discountCode),
    enabled: Boolean(token),
    retry: false,
    staleTime: 30_000,
  });
}
