import { apiClient } from "@/lib/api-client";
import { resolveApiResponse, type ApiResponse } from "@/lib/api-response";
import type { CreateProductCommentInput, CreatedProductComment, ProductBrandListItem, ProductDetail, ProductSearchInput, ProductSearchResult } from "../types/product";

export async function searchProducts(input: ProductSearchInput, signal?: AbortSignal): Promise<ProductSearchResult> {
  const normalizedInput = input.name
    ? { ...input, name: input.name.replace(/[۰-۹٠-٩]/g, (digit) => String(digit.charCodeAt(0) - (digit >= "۰" ? 1776 : 1632))) }
    : input;
  const { data } = await apiClient.post<ApiResponse<ProductSearchResult>>("/Product/Search", normalizedInput, { signal });
  return resolveApiResponse(data, "بارگذاری محصولات انجام نشد.");
}

export async function getProductDetail(id: number, signal?: AbortSignal): Promise<ProductDetail> {
  const { data } = await apiClient.get<ApiResponse<ProductDetail>>(`/Product/Detail/${id}`, { signal });
  return resolveApiResponse(data, "بارگذاری این محصول انجام نشد.");
}

export async function getProductBrands(signal?: AbortSignal): Promise<ProductBrandListItem[]> {
  const { data } = await apiClient.get<ApiResponse<ProductBrandListItem[]>>("/Product/Brand", { signal });
  return resolveApiResponse(data, "بارگذاری برندها انجام نشد.");
}

export async function createProductComment(productId: number, input: CreateProductCommentInput): Promise<CreatedProductComment> {
  const { data } = await apiClient.post<ApiResponse<CreatedProductComment>>(`/Product/Comment/${productId}`, input);
  return resolveApiResponse(data, "ثبت نظر انجام نشد.");
}
