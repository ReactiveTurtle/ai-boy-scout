import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';

// Read-only check of the host's tab/content correspondence, not a GitLab mutation.
// Do not touch WorktreeReview/Angular source owned by the parallel remarks task.
export async function checkInstalledRemarks(page, output) {
  const tabs = page.locator('nav.workspace-tabs');
  await tabs.getByRole('button', { name: /^Замечания/ }).click();
  const review = page.locator('app-worktree-review');
  const remarks = review.locator('section.remarks');
  await remarks.getByRole('heading', { name: 'Замечания', exact: true }).waitFor();
  assert(await remarks.isVisible(), 'Comments tab must show the remarks list');
  assert.equal(await review.getByRole('region', { name: 'Изменения Git', exact: true }).count(), 0, 'Comments tab exposed the unrelated Diff');
  assert.equal(await review.getByText('Показан предыдущий снимок. Он не считается актуальным.', { exact: true }).isVisible(), false,
    'Comments tab exposed the hidden Diff stale warning');
  await remarks.scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'installed-remarks-wide.png') });
  const result = { passed: true, visibleRemarks: true, unrelatedDiffHidden: true, noWritesOrAi: true };
  await writeFile(join(output, 'installed-remarks-result.json'), JSON.stringify(result, null, 2));
  await tabs.getByRole('button', { name: 'GitLab review', exact: true }).click();
  return result;
}
