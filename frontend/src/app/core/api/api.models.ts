export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export type AiProviderKind = 'Gemini' | 'OpenAi' | 'OpenCode' | 'Simulated';
export type SecondaryMatchStrategy = 'Cheapest' | 'BestQuality' | 'Both';
export type OrderStatus =
  | 'Draft'
  | 'Submitted'
  | 'Approved'
  | 'Rejected'
  | 'PurchaseSubmitted'
  | 'PartiallyPurchased'
  | 'PurchaseFailed'
  | 'Completed';

export interface CountryResponse {
  id: string;
  code: string;
  name: string;
  currencyCode: string;
  isEnabled: boolean;
}

export interface StoreResponse {
  id: string;
  name: string;
  baseUrl: string;
  countryCode: string;
  lookupPriority: number;
  isEnabled: boolean;
  autoPurchaseEnabled: boolean;
  autoPurchaseEndpointUrl: string | null;
  hasCredentials: boolean;
  notes: string | null;
  createdAt: string;
}

export interface CreateStoreRequest {
  name: string;
  baseUrl: string;
  countryCode: string;
  lookupPriority: number;
  isEnabled: boolean;
  autoPurchaseEnabled: boolean;
  autoPurchaseEndpointUrl?: string | null;
  accountUsername?: string | null;
  accountSecret?: string | null;
  notes?: string | null;
}

export interface AiProviderResponse {
  id: string;
  tenantId: string;
  name: string;
  providerKind: AiProviderKind;
  baseUrl: string | null;
  modelName: string;
  apiKeyHint: string;
  maxParallelStores: number;
  catalogCacheTtlHours: number;
  isActive: boolean;
  status: string;
  remainingCredits: number | null;
  creditsCurrency: string | null;
  lastCheckedAt: string | null;
  lastStatusMessage: string | null;
  createdAt: string;
}

export interface CreateAiProviderRequest {
  name: string;
  providerKind: AiProviderKind;
  baseUrl?: string | null;
  modelName: string;
  apiKey: string;
  setActive: boolean;
  maxParallelStores?: number;
  catalogCacheTtlHours?: number;
}

export interface ProductMatchResponse {
  id: string;
  storeConfigId: string;
  storeName: string;
  storePriority: number;
  productTitle: string;
  productSku: string;
  productUrl: string;
  price: number;
  currencyCode: string;
  matchCategory: 'PrimaryPriority' | 'Cheapest' | 'BestQuality' | string;
  confidenceScore: number;
  aiReasoning: string | null;
  isSelected: boolean;
}

export interface OrderItemResponse {
  id: string;
  orderId: string;
  itemName: string;
  description: string | null;
  quantity: number;
  secondaryMatchOverride: SecondaryMatchStrategy | null;
  hasPhoto: boolean;
  photoContentType: string | null;
  photoSizeBytes: number | null;
  selectedMatchId: string | null;
  unitPrice: number | null;
  lineTotal: number | null;
  lastLookupAt: string | null;
  nextLookupAllowedAt: string | null;
  purchaseStatus: string;
  externalPurchaseReference: string | null;
  purchaseMessage: string | null;
  purchasedAt: string | null;
  matches: ProductMatchResponse[];
}

export interface OrderSummaryResponse {
  id: string;
  orderNumber: string;
  title: string;
  countryCode: string;
  status: OrderStatus;
  secondaryMatchPreference: SecondaryMatchStrategy;
  autoPurchaseOnApproval: boolean;
  totalAmount: number;
  currencyCode: string;
  itemCount: number;
  createdAt: string;
  submittedAt: string | null;
  reviewedAt: string | null;
}

export interface OrderDetailResponse {
  id: string;
  orderNumber: string;
  title: string;
  countryCode: string;
  notes: string | null;
  status: OrderStatus;
  secondaryMatchPreference: SecondaryMatchStrategy;
  autoPurchaseOnApproval: boolean;
  requestedByUserId: string | null;
  submittedAt: string | null;
  reviewedByUserId: string | null;
  reviewedAt: string | null;
  reviewNotes: string | null;
  totalAmount: number;
  currencyCode: string;
  createdAt: string;
  items: OrderItemResponse[];
}

export interface UserProfileResponse {
  id: string;
  email: string;
  fullName: string;
  tenantId: string | null;
  isActive: boolean;
  roles: string[];
  createdAt: string;
}

export interface AuditLogResponse {
  id: string;
  tenantId: string | null;
  occurredAt: string;
  action: string;
  entityType: string;
  entityId: string;
  actorUserId: string | null;
  correlationId: string | null;
  ipAddress: string | null;
  changedFields: string | null;
  details: string | null;
}
