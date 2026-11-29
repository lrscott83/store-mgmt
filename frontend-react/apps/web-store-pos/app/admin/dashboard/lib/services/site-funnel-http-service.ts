import type { BaseResponseModel } from '@store-mgmt/domain';
import { apiClient } from '~/shared/lib/http/api-client';
import { localToday } from './usage-http-service';

/** Dense per-day funnel buckets, oldest day first, one entry per requested day. */
export interface SiteFunnel {
  landingVisitors: number[];
  registerPageVisitors: number[];
  loginPageVisitors: number[];
  completedRegistrations: number[];
  successfulAuthentications: number[];
}

export const siteFunnelHttpService = {
  async getFunnel(
    days: 7 | 30,
    today: string = localToday(),
  ): Promise<BaseResponseModel<SiteFunnel>> {
    const query = new URLSearchParams({
      today,
      days: String(days),
      timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
    });
    const response = await apiClient.get<BaseResponseModel<SiteFunnel>>(
      `/v1/site-telemetry/funnel?${query.toString()}`,
    );
    return response.data;
  },
};
