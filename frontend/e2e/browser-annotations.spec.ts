import { expect, test } from '@playwright/test';

test('CSP enables inline annotation styles only in the explicit development mode', async ({ page }) => {
  const response = await page.goto('/');
  expect(response?.ok()).toBe(true);
  expect(await response?.headerValue('content-security-policy')).toBeTruthy();

  const result = await page.evaluate(() => {
    const host = document.createElement('div');
    const shadow = host.attachShadow({ mode: 'open' });
    const style = document.createElement('style');
    style.textContent = '.annotation-marker { position: fixed; }';
    const marker = document.createElement('div');
    marker.className = 'annotation-marker';
    marker.setAttribute('style', 'display: none');
    const script = document.createElement('script');
    script.textContent = "document.currentScript.dataset.executed = 'true';";

    shadow.append(style, marker);
    document.body.append(host, script);
    try {
      const markerStyle = getComputedStyle(marker);
      return {
        position: markerStyle.position,
        display: markerStyle.display,
        inlineScriptExecuted: script.dataset.executed === 'true',
      };
    } finally {
      host.remove();
      script.remove();
    }
  });

  expect(result).toEqual({
    position: process.env.LUDUS_E2E_ANNOTATIONS === '1' ? 'fixed' : 'static',
    display: 'block',
    inlineScriptExecuted: false,
  });
});
