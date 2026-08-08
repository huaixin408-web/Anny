(() => {
  const byId = (id) => document.getElementById(id);
  document.querySelectorAll('[data-dialog-open]').forEach((button) => {
    button.addEventListener('click', () => byId(button.dataset.dialogOpen)?.showModal());
  });
  document.querySelectorAll('[data-dialog-close]').forEach((button) => {
    button.addEventListener('click', () => button.closest('dialog')?.close());
  });
  document.querySelectorAll('dialog').forEach((dialog) => {
    dialog.addEventListener('click', (event) => { if (event.target === dialog) dialog.close(); });
  });
  document.querySelectorAll('[data-confirm]').forEach((button) => {
    button.addEventListener('click', (event) => { if (!window.confirm(button.dataset.confirm)) event.preventDefault(); });
  });
  document.querySelectorAll('form').forEach((form) => {
    form.addEventListener('submit', () => {
      const submit = form.querySelector('[data-busy-text]');
      if (submit) { submit.disabled = true; submit.textContent = submit.dataset.busyText; }
    });
  });
  document.querySelectorAll('[data-edit-task]').forEach((button) => {
    button.addEventListener('click', () => {
      const dialog = byId('edit-task');
      if (!dialog) return;
      ['id','title','owner','project','status','percent','priority','start','end','tags','notes','block','version'].forEach((name) => {
        const field = dialog.querySelector(`[data-field="${name}"]`);
        if (field) field.value = button.dataset[name] || '';
      });
      dialog.showModal();
    });
  });
})();
