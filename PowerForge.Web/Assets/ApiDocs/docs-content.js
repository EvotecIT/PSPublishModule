(function() {
  var content = document.querySelector('.api-content');
  if (!content) return;

  // Parameter sets: one choice filters the syntaxes and the parameters.
  function initParameterSets() {
    var syntaxes = Array.prototype.slice.call(content.querySelectorAll('.member-card[data-parameter-set]'));
    var parameters = Array.prototype.slice.call(content.querySelectorAll('[data-parameter-sets]'));
    if (syntaxes.length < 2 || !parameters.length) return;

    var choice = document.createElement('div');
    choice.className = 'parameter-set-choice';
    var label = document.createElement('label');
    label.htmlFor = 'api-parameter-set';
    label.textContent = 'Parameter set';
    var select = document.createElement('select');
    select.id = 'api-parameter-set';
    select.add(new Option('All (' + syntaxes.length + ')', ''));
    syntaxes.forEach(function(card) {
      select.add(new Option(card.dataset.parameterSetName, card.dataset.parameterSet));
    });
    choice.appendChild(label);
    choice.appendChild(select);
    syntaxes[0].parentNode.insertBefore(choice, syntaxes[0]);

    var status = document.createElement('p');
    status.className = 'parameter-set-status';
    status.setAttribute('role', 'status');
    var statusText = document.createElement('span');
    var showAll = document.createElement('button');
    showAll.type = 'button';
    showAll.textContent = 'Show all parameters';
    showAll.hidden = true;
    status.appendChild(statusText);
    status.appendChild(showAll);
    var list = parameters[0].parentNode;
    list.parentNode.insertBefore(status, list);

    function apply() {
      var value = select.value;
      syntaxes.forEach(function(card) { card.hidden = value !== '' && card.dataset.parameterSet !== value; });
      parameters.forEach(function(item) { item.hidden = value !== '' && item.dataset.parameterSets.split(' ').indexOf(value) < 0; });
      statusText.textContent = value === '' ? '' : 'Parameters of ' + select.options[select.selectedIndex].text + '. ';
      showAll.hidden = value === '';
    }

    // A link to something the choice hides shows everything again.
    function revealTarget(hash) {
      var id = '';
      try { id = decodeURIComponent(hash.slice(1)); } catch (error) { return; }
      var target = id && document.getElementById(id);
      if (!target || !target.closest('[data-parameter-set][hidden],[data-parameter-sets][hidden]')) return;
      select.value = '';
      apply();
      target.scrollIntoView();
    }

    select.addEventListener('change', apply);
    showAll.addEventListener('click', function() {
      select.value = '';
      apply();
      list.tabIndex = -1;
      list.focus({ preventScroll: true });
    });
    window.addEventListener('hashchange', function() { revealTarget(location.hash); });
    // Following a link to the current address changes nothing, so there is no hashchange.
    document.addEventListener('click', function(event) {
      var link = event.target.closest && event.target.closest('a[href*="#"]');
      if (link && link.hash === location.hash && link.href === location.href) revealTarget(link.hash);
    });
  }

  // Copy buttons. A theme that adds its own keeps it, whenever its script runs.
  function initCopyButtons() {
    if (!navigator.clipboard || !navigator.clipboard.writeText) return;
    var foreign = 'button:not(.pf-copy__button),[role="button"],[class*="copy" i]:not(.pf-copy,.pf-copy__button)';

    function hasOwnButton(pre) {
      if (pre.querySelector(foreign)) return true;
      var anchor = pre;
      while (anchor.parentElement && anchor.parentElement !== content && anchor.parentElement.tagName !== 'SECTION' &&
             anchor.parentElement.querySelectorAll('pre').length === 1) {
        anchor = anchor.parentElement;
        if (anchor.querySelector(foreign)) return true;
      }
      return [anchor.previousElementSibling, anchor.nextElementSibling].some(function(node) {
        if (!node || node.matches('.example-media')) return false;
        return node.matches(foreign) || (!node.querySelector('pre') && node.querySelector(foreign) !== null);
      });
    }

    function add(pre) {
      var code = pre.querySelector('code');
      if (!code || pre.closest('.pf-copy') || hasOwnButton(pre)) return;
      var wrapper = document.createElement('div');
      wrapper.className = 'pf-copy';
      var button = document.createElement('button');
      button.type = 'button';
      button.className = 'pf-copy__button';
      button.textContent = 'Copy';
      var timer = 0;
      function show(text) {
        button.textContent = text;
        window.clearTimeout(timer);
        timer = window.setTimeout(function() { button.textContent = 'Copy'; }, 2000);
      }
      button.addEventListener('click', function() {
        navigator.clipboard.writeText(code.textContent).then(function() { show('Copied'); }, function() { show('Copy failed'); });
      });
      pre.parentNode.insertBefore(wrapper, pre);
      wrapper.appendChild(pre);
      wrapper.appendChild(button);
    }

    function removeDuplicates() {
      content.querySelectorAll('.pf-copy').forEach(function(wrapper) {
        var pre = wrapper.querySelector('pre');
        if (pre && !hasOwnButton(pre)) return;
        wrapper.querySelector('.pf-copy__button').remove();
        while (wrapper.firstChild) wrapper.parentNode.insertBefore(wrapper.firstChild, wrapper);
        wrapper.remove();
      });
    }

    content.querySelectorAll('pre.example-code-block').forEach(add);
    new MutationObserver(removeDuplicates).observe(content, { childList: true, subtree: true });
  }

  initParameterSets();
  if (document.readyState === 'complete') initCopyButtons();
  else window.addEventListener('load', initCopyButtons);
})();
