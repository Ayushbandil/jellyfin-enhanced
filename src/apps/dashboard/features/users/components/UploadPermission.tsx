import React, { type FC } from 'react';

import CheckBoxElement from 'elements/CheckBoxElement';
import Input from 'elements/emby-input/Input';
import globalize from 'lib/globalize';

import { DEFAULT_UPLOAD_LIMIT } from '../utils/uploadPolicy';

/** The upload settings of a user. */
const UploadPermission: FC = () => (
    <>
        <div className='checkboxContainer checkboxContainer-withDescription'>
            <CheckBoxElement
                className='chkEnableUploading'
                title='OptionAllowContentUpload'
            />
            <div className='fieldDescription checkboxFieldDescription'>
                {globalize.translate('OptionAllowContentUploadHelp')}
            </div>
        </div>
        <div className='inputContainer hide' id='fldUploadLimit'>
            <Input
                type='number'
                id='txtUploadLimit'
                label={globalize.translate('LabelUploadLimit')}
                defaultValue={DEFAULT_UPLOAD_LIMIT}
                min={1} step={1}
            />
            <div className='fieldDescription'>
                {globalize.translate('LabelUploadLimitHelp')}
            </div>
        </div>
    </>
);

export default UploadPermission;
