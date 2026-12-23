import api from './client';
import type { Category } from '../types';

export const getCategories = () =>
  api.get<Category[]>('/categories').then(r => r.data);

export const createCategory = (data: { name: string; parentId?: number }) =>
  api.post<Category>('/categories', data).then(r => r.data);

// Full PUT — both fields are required by the backend and always overwritten.
export const updateCategory = (id: number, data: { name: string; parentId: number | null }) =>
  api.put<Category>(`/categories/${id}`, data).then(r => r.data);

export const deleteCategory = (id: number) =>
  api.delete(`/categories/${id}`);

/** Marks a category as counted on the year-end tax report. */
export const setCategoryTaxRelated = (id: number, isTaxRelated: boolean) =>
  api.patch(`/categories/${id}/tax`, { isTaxRelated });
