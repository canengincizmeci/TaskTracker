import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { after, before, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

let vite;
let analytics;
let axiosClient;
let uiMessages;

before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL('..', import.meta.url)),
    server: { middlewareMode: true },
    appType: 'custom',
    logLevel: 'silent',
  });
  analytics = await vite.ssrLoadModule('/src/analytics/productAnalytics.ts');
  axiosClient = (await vite.ssrLoadModule('/src/api/axiosClient.ts')).default;
  uiMessages = (await vite.ssrLoadModule('/src/i18n/uiMessages.ts')).uiMessages;
});

after(async () => {
  await vite?.close();
});

test('productAnalytics gates events behind opt-in consent and deduplicates StrictMode page views', async () => {
  const sentBatches = [];
  const originalPost = axiosClient.post.bind(axiosClient);
  axiosClient.post = async (_url, body) => {
    sentBatches.push(body);
    return {
      data: { acceptedCount: 1, rejectedNoConsentCount: 0, duplicateCount: 0 },
      status: 200,
    };
  };

  try {
    analytics.resetProductAnalyticsForTests();
    assert.equal(analytics.getProductAnalyticsConsent(), false);

    // Without consent, nothing is queued or flushed
    analytics.trackPageView('/tasks');
    analytics.trackFeatureUsed('task_filter');
    await analytics.flushProductAnalytics();
    assert.equal(sentBatches.length, 0);

    // Enable consent
    analytics.setProductAnalyticsConsent(true);
    assert.equal(analytics.getProductAnalyticsConsent(), true);

    // StrictMode double invocation for identical route within dedup window -> 1 page_view
    analytics.trackPageView('/tasks');
    analytics.trackPageView('/tasks');
    analytics.trackFeatureUsed('task_filter');
    await analytics.flushProductAnalytics();

    const allEvents = sentBatches.flatMap((b) => b.events ?? []);
    const pageViews = allEvents.filter((e) => e.eventType === 'page_view');
    const features = allEvents.filter((e) => e.eventType === 'feature_used');
    assert.equal(pageViews.length, 1);
    assert.equal(features.length, 1);

    // Session end emits session_ended
    analytics.trackPageExit('/tasks', 2500);
    analytics.trackRouteTransition('/workspaces', '/tasks', 'spa_link');
    analytics.trackSearchResults('tasks', 0);
    analytics.trackClientError('uncaught_error', '/workspaces');
    analytics.trackPagePerformance('/tasks', 310, 45);
    await analytics.endProductAnalyticsSession();
    const afterEnd = sentBatches.flatMap((b) => b.events ?? []);
    assert.ok(afterEnd.some((e) => e.eventType === 'session_ended'));
    assert.ok(afterEnd.some((e) => e.eventType === 'page_exit'));
    assert.ok(afterEnd.some((e) => e.eventType === 'route_transition'));
    assert.ok(afterEnd.some((e) => e.eventType === 'search_no_results'));
    assert.ok(afterEnd.some((e) => e.eventType === 'client_error'));
    assert.ok(afterEnd.some((e) => e.eventType === 'page_performance'));
  } finally {
    axiosClient.post = originalPost;
    analytics.resetProductAnalyticsForTests();
  }
});

test('productAnalytics swallows network errors without crashing the UI', async () => {
  const originalPost = axiosClient.post.bind(axiosClient);
  axiosClient.post = async () => {
    throw new Error('Network unreachable');
  };

  try {
    analytics.resetProductAnalyticsForTests();
    analytics.setProductAnalyticsConsent(true);
    analytics.trackFrontendError('boundary', '500');
    await assert.doesNotReject(() => analytics.flushProductAnalytics());
  } finally {
    axiosClient.post = originalPost;
    analytics.resetProductAnalyticsForTests();
  }
});

test('AdminDashboardPage, PrivacySettingsPage, and EN/TR translations include G5 product analytics keys', () => {
  const keys = Object.keys(uiMessages).filter(
    (k) => k.startsWith('privacyCenter.productAnalytics') || k.startsWith('admin.'),
  );
  assert.ok(keys.length >= 28, `Expected at least 28 productAnalytics/admin i18n keys, found ${keys.length}`);
  for (const key of keys) {
    assert.ok(uiMessages[key][0]?.length > 0, `Missing EN text for ${key}`);
    assert.ok(uiMessages[key][1]?.length > 0, `Missing TR text for ${key}`);
  }

  const adminPage = fs.readFileSync(path.resolve('src/pages/AdminDashboardPage.tsx'), 'utf8');
  assert.match(adminPage, /AdminAnalyticsPanel/);

  const adminPanel = fs.readFileSync(path.resolve('src/components/analytics/AdminAnalyticsPanel.tsx'), 'utf8');
  assert.match(adminPanel, /getProductAnalyticsAdminSummary/);
  assert.match(adminPanel, /getAdminEngagementAnalytics/);
  assert.match(adminPanel, /getAdminFeatureAdoption/);
  assert.match(adminPanel, /getAdminWorkflowAnalytics/);
  assert.match(adminPanel, /getAdminFunnels/);
  assert.match(adminPanel, /getAdminRetention/);
  assert.match(adminPanel, /getAdminSystemPerformance/);
  assert.match(adminPanel, /getAdminSecurityAudit/);
  assert.match(adminPanel, /getAdminPipelineHealth/);

  const privacyPage = fs.readFileSync(path.resolve('src/pages/PrivacySettingsPage.tsx'), 'utf8');
  assert.match(privacyPage, /getProductAnalyticsConsentStatus/);
  assert.match(privacyPage, /updateProductAnalyticsConsent/);
});

test('G5.3.2 session_ended binds sessionId, includes outcome, and deduplicates per session', async () => {
  const sentBatches = [];
  const originalPost = axiosClient.post.bind(axiosClient);
  axiosClient.post = async (_url, body) => {
    sentBatches.push(body);
    return { data: { acceptedCount: 1, rejectedNoConsentCount: 0, duplicateCount: 0 }, status: 200 };
  };

  try {
    analytics.resetProductAnalyticsForTests();
    analytics.setProductAnalyticsSessionId('11111111-1111-4111-8111-111111111111');
    analytics.setProductAnalyticsConsent(true);
    analytics.trackPageView('/tasks');
    await analytics.endProductAnalyticsSession('explicit_logout');
    await analytics.endProductAnalyticsSession('explicit_logout');

    const events = sentBatches.flatMap((b) => b.events ?? []);
    const ended = events.filter((e) => e.eventType === 'session_ended');
    assert.equal(ended.length, 1);
    assert.equal(ended[0].sessionId, '11111111-1111-4111-8111-111111111111');
    assert.equal(ended[0].properties.outcome, 'explicit_logout');
  } finally {
    axiosClient.post = originalPost;
    analytics.resetProductAnalyticsForTests();
  }
});

test('G5.3.2 page_performance rejects zero/NaN, clamps bounds, strips query params, and handles missing performance API', async () => {
  const sentBatches = [];
  const originalPost = axiosClient.post.bind(axiosClient);
  axiosClient.post = async (_url, body) => {
    sentBatches.push(body);
    return { data: { acceptedCount: 1, rejectedNoConsentCount: 0, duplicateCount: 0 }, status: 200 };
  };

  try {
    analytics.resetProductAnalyticsForTests();
    analytics.setProductAnalyticsConsent(true);

    // Zero, negative, and NaN must be ignored
    analytics.trackPagePerformance('/tasks', 0);
    analytics.trackPagePerformance('/tasks', -10);
    analytics.trackPagePerformance('/tasks', Number.NaN);

    // Query params & hashes stripped; excessive load clamped to 600000; deduped within window
    analytics.trackPagePerformance('/workspaces?token=secret#frag', 999999, 42, 'initial_load');
    analytics.trackPagePerformance('/workspaces?other=1', 250, 42, 'initial_load');
    analytics.trackPagePerformance('/privacy', 35, undefined, 'spa_link');

    await analytics.flushProductAnalytics();
    const perfEvents = sentBatches
      .flatMap((b) => b.events ?? [])
      .filter((e) => e.eventType === 'page_performance');

    assert.equal(perfEvents.length, 2);
    assert.equal(perfEvents[0].properties.route, '/workspaces');
    assert.equal(perfEvents[0].properties.loadTimeMs, '600000');
    assert.equal(perfEvents[0].properties.ttfbMs, '42');
    assert.equal(perfEvents[0].properties.navigationSource, 'initial_load');
    assert.equal(perfEvents[1].properties.route, '/privacy');
    assert.equal(perfEvents[1].properties.loadTimeMs, '35');
    assert.equal(perfEvents[1].properties.navigationSource, 'spa_link');

    // Unsupported performance API returns null gracefully without throwing
    const originalPerf = globalThis.performance;
    try {
      Object.defineProperty(globalThis, 'performance', { value: undefined, configurable: true });
      assert.equal(analytics.measureInitialNavigationPerformance(), null);
    } finally {
      Object.defineProperty(globalThis, 'performance', { value: originalPerf, configurable: true });
    }
  } finally {
    axiosClient.post = originalPost;
    analytics.resetProductAnalyticsForTests();
  }
});
