import { html, render } from 'lit';
import { uiButton, buttonVariants, buttonColors } from '../../src/Plugins/UI/button.mjs';
let clicks = 0;
const clicked = () => { document.querySelector('#clicks').textContent = String(++clicks); };
render(html`<main><header><p>TODOGRAPH · UI-003</p><h1>Кнопки</h1><p>Один компонент · три варианта · шесть цветов</p></header>
  <section class="matrix" aria-label="Варианты кнопок">
    <span></span>${buttonColors.map(color => html`<strong>${color}</strong>`)}
    ${buttonVariants.map(variant => html`<strong>${variant}</strong>${buttonColors.map(color => uiButton({ label: color === 'red' ? 'Удалить' : color === 'gray' ? 'Отмена' : color === 'yellow' ? 'Архивировать' : color === 'green' ? 'Подтвердить' : color === 'blue' ? 'Открыть' : 'Проверить', color, variant, onClick: clicked }))}`)}
  </section>
  <h2>Состояния и действия</h2><section class="states" aria-label="Состояния кнопок">
    ${uiButton({ label: 'Восстановить ветку', icon: 'account_tree', color: 'green', onClick: clicked })}
    ${uiButton({ label: 'Недоступно', color: 'gray', variant: 'outlined', disabled: true, onClick: clicked })}
    ${uiButton({ label: 'Архивировать', busyLabel: 'Архивируем…', color: 'yellow', variant: 'fill-outlined', busy: true, onClick: clicked })}
    ${uiButton({ label: 'Удалить', busyLabel: 'Удаляем…', color: 'red', variant: 'fill-outlined', busy: true, onClick: clicked })}
    ${uiButton({ label: 'Открыть ход операции', busyLabel: 'Проверяем…', color: 'blue', variant: 'outlined', busy: true, allowWhileBusy: true, onClick: clicked })}
    ${uiButton({ label: 'Удалить из архива', color: 'red', variant: 'fill-outlined', compact: true, onClick: clicked })}
  </section><p>Нажатий: <output id="clicks">0</output>. Демонстрация без API и реальных операций.</p>
  <h2>Длинные подписи</h2><section class="states">${uiButton({ label: 'Восстановить сохранённые коммиты и локальную ветку', color: 'green', variant: 'outlined', onClick: clicked })}</section>
</main>`, document.body);
