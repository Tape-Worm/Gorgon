// Parameters to control the filter.
struct SobelData
{
	int inputTextureHandle;
	int outputTextureHandle;
	int textureWidth;
	int textureHeight;
	int thickness;
	float threshold;
};

ConstantBuffer<SobelData> _sobelData : register(b0);

// Function to gray scale a pixel.
float Luminance(float3 sourceRgb)
{
	return (sourceRgb.r + sourceRgb.g + sourceRgb.b) / 3.0f;
}

[numthreads(32, 32, 1)]
void SobelCS(uint3 threadID : SV_DispatchThreadID)
{
	// Clip to the texture size.
	if ((threadID.x >= _sobelData.textureWidth) || (threadID.y >= _sobelData.textureHeight))
	{
		return;
	}

	Texture2D<float4> _inputTexture = ResourceDescriptorHeap[_sobelData.inputTextureHandle];
	RWTexture2D<float4> _outputTexture = ResourceDescriptorHeap[_sobelData.outputTextureHandle];

	float4 inputValue = _inputTexture[threadID.xy];

	// This is based on the optimized Sobel algorithm found at http://homepages.inf.ed.ac.uk/rbf/HIPR2/sobel.htm
	float value1 = Luminance(_inputTexture[threadID.xy + float2(-_sobelData.thickness, -_sobelData.thickness)].rgb);
	float value2 = Luminance(_inputTexture[threadID.xy + float2(0, -_sobelData.thickness)].rgb);
	float value3 = Luminance(_inputTexture[threadID.xy + float2(_sobelData.thickness, -_sobelData.thickness)].rgb);
	float value4 = Luminance(_inputTexture[threadID.xy + float2(-_sobelData.thickness, 0)].rgb);
	float value5 = Luminance(inputValue.rgb);
	float value6 = Luminance(_inputTexture[threadID.xy + float2(_sobelData.thickness, 0)].rgb);
	float value7 = Luminance(_inputTexture[threadID.xy + float2(-_sobelData.thickness, _sobelData.thickness)].rgb);
	float value8 = Luminance(_inputTexture[threadID.xy + float2(0, _sobelData.thickness)].rgb);
	float value9 = Luminance(_inputTexture[threadID.xy + float2(_sobelData.thickness, _sobelData.thickness)].rgb);

	float sobelX = mad(2, value2, value1 + value3) - mad(2, value8, value7 + value9);
	float sobelY = mad(2, value6, value3 + value9) - mad(2, value4, value1 + value7);
	
	float edgeSqr = (sobelX * sobelX + sobelY * sobelY);
	float result = 1.0 - (edgeSqr > _sobelData.threshold * _sobelData.threshold);
		
	// We need to pack the value into an integer value for our output.
	_outputTexture[threadID.xy] = float4(float3(result, result, result) * inputValue.rgb, result < 0.001f ? 1 : inputValue.a);
}