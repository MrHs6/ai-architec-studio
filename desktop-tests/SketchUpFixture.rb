# Contract fixture only. Run in standalone Ruby, never inside SketchUp.
require 'tmpdir'
require 'json'
require 'securerandom'
$LOADED_FEATURES << 'sketchup.rb'
module Sketchup
  def self.version = '26.1'
  def self.active_model = @model
  def self.select(model)
    @model = model
  end
end
module UI
  def self.start_timer(*args, &timer)
    @callback = timer
  end
  def self.tick = @callback.call
end
Dir.mktmpdir do |root|
  ENV['LOCALAPPDATA'] = root
  load File.expand_path('../desktop/Connectors/architec_studio.rb', __dir__)
  model = Struct.new(:path,:title,:pages,:selection,:entities,:bounds).new(
    'C:/Test/خانه.skp', 'خانه', Struct.new(:selected_page).new(Struct.new(:name).new('Page 1')),
    [], [], Struct.new(:valid?).new(false))
  def model.save_copy(path)
    File.binwrite(path, "fixture")
  end
  Sketchup.select(model)
  def send_request(command='get_context', args={}, expires=20)
    base = File.join(ENV['LOCALAPPDATA'], 'AIArchiTec','Sessions','SketchUp',Process.pid.to_s,SecureRandom.hex(16))
    File.binwrite(base+'.req', JSON.generate(command:command,args:args,expires:Time.now.to_i+expires))
    UI.tick
    raise 'request was replayable' if File.exist?(base+'.req')
    JSON.parse(File.binread(base+'.out'))
  end
  info = send_request
  raise info.inspect unless info['edition']=='2026' && info['document']=='خانه'
  args = {document_id:info.fetch('document_id'),request_id:SecureRandom.uuid}
  result = send_request('save_copy',args)
  raise result.inspect unless result['bytes']==7 && result == send_request('save_copy',args)
  raise unless send_request('get_context',{},-1)['error']
  raise unless send_request('create_mesh',args.merge(request_id:'bad'))['error']
  Sketchup.select(model.dup)
  raise unless send_request('save_copy',args)['error']
  puts 'PASS SketchUp fixture: Unicode, active tab, export, retry, expiry and invalid ID'
end
