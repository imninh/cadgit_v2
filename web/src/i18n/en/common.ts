import type {SameShape} from '../types';
import type {common as viCommon} from '../vi/common';

export const common: SameShape<typeof viCommon> = {
  actions: {
    save: 'Save',
    saving: 'Saving…',
    saveChanges: 'Save changes',
    cancel: 'Cancel',
    close: 'Close',
    delete: 'Delete',
    deleting: 'Deleting…',
    remove: 'Remove',
    add: 'Add',
    adding: 'Adding…',
    create: 'Create',
    creating: 'Creating…',
    edit: 'Edit',
    retry: 'Try again',
    copy: 'Copy',
    copied: 'Copied',
    loadMore: 'Load more',
    send: 'Send',
    sending: 'Sending…',
  },
  states: {
    loading: 'Loading…',
    noResultsTitle: 'No results found',
    noResultsDescription: 'Nothing matches "{query}".',
    noAccessHint: 'This page does not exist or you do not have permission to view it.',
    noAccessLogin: 'Sign in',
    noAccessAfterLogin: 'with a different account and try again.',
  },
  crash: {
    title: 'This page could not be displayed',
    description: 'The rest of cadgit still works. Reload the page, and contact your administrator if it keeps failing.',
    reload: 'Reload page',
  },
  visibility: {
    private: 'Private',
    public: 'Public',
  },
  confirmDialog: {
    type: 'Type',
    toConfirm: 'to confirm:',
    inputLabel: 'Type {text} to confirm',
  },
  validate: {
    repoNameEmpty: 'Repository name cannot be empty.',
    repoNameTooLong: 'Repository name can be at most 100 characters.',
    repoNameChars: 'Repository name may only contain letters, digits and . _ - .',
    descriptionTooLong: 'Description can be at most 500 characters.',
    usernameEmpty: 'Username cannot be empty.',
    passwordEmpty: 'Password cannot be empty.',
  },
  percentBelow: '< 0.1%',
};
