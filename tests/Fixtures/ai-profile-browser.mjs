/** Explicitly save the real picker after a test changes its model/variant. No AI request is made. */
export async function saveAiProfile(scope) {
  const button = scope.getByRole('button', { name: 'Сохранить для сценария', exact: true }).first();
  if (await button.count()) { await button.click(); await button.waitFor({ state: 'hidden' }); }
}
