import { operatorPost } from './auth.js';

const password = document.getElementById('password');
const submit = document.getElementById('sign-in');
const feedback = document.getElementById('feedback');
document.getElementById('login').onsubmit = async event => {
  event.preventDefault();
  if (submit.disabled) return;
  submit.disabled = true;
  feedback.textContent = '';
  try {
    const response = await operatorPost('/api/auth/login', { password: password.value });
    if (response.status === 204) return location.replace('/');
    feedback.textContent = response.status === 401 ? 'Неверный пароль.'
      : response.status === 429 ? 'Слишком много попыток. Повторите через минуту.'
      : 'Не удалось войти. Попробуйте ещё раз.';
  } catch {
    feedback.textContent = 'Нет связи с сервером.';
  } finally {
    password.value = '';
    submit.disabled = false;
    password.focus();
  }
};
